using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Saw Runner chaser AI and animation driver:
/// - Default: random NavMesh patrol across the map at walkSpeed (2.1 m/s).
/// - On sight: sprints after the player at chaseSpeed (4.5 m/s, below the player's 5.2 m/s sprint
///   so a sprinting player can slowly gain distance).
/// - When sight is lost (behind cover or inside a closed cabinet) for 10s, reverts to random patrol.
/// - Drives Speed / Cycle parameters on the Animator per SAW_RUNNER_ANIMATION.md.
/// </summary>
public class SawRunnerAI : MonoBehaviour
{
    public enum AIState { Patrol, Chase }

    [Header("References")]
    public PlayerController player;
    public Animator animator;

    [Header("Movement & Senses")]
    public float walkSpeed = 2.1f;
    public float chaseSpeed = 4.5f;
    public float searchSpeed = 3.2f;
    public float awarenessRange = 35f;
    public float fovAngle = 150f;
    public float proximitySenseRange = 4.5f;
    public float catchRange = 1.45f;
    public float loseSightSeconds = 10f;
    public float repathInterval = 0.2f;
    public Bounds patrolBounds = new Bounds(Vector3.zero, new Vector3(80f, 10f, 80f));

    [Header("Book Pressure (shrinking search area)")]
    public float maxSearchRadius = 40f;
    public float minSearchRadius = 10f;

    [Header("Animation (SAW_RUNNER_ANIMATION.md)")]
    public string speedParameter = "Speed";
    public string cycleParameter = "Cycle";
    public float clipGroundSpeed = 5.06f;

    [Header("Audio")]
    public AudioSource footstepSource;
    public AudioClip[] footstepClips = new AudioClip[0];
    public float stepDistance = 1.35f;
    public float patrolStepVolume = 0.72f;
    public float chaseStepVolume = 0.95f;
    public AudioSource voiceSource;
    public AudioClip searchingVoiceClip;
    public AudioClip spottedVoiceClip;
    public AudioClip caughtVoiceClip;
    [Range(0f, 1f)] public float voiceVolume = 0.95f;

    NavMeshAgent agent;
    NavMeshPath reusablePath;
    AIState state = AIState.Patrol;
    bool aiActive;
    bool hasSpeedParam;
    bool hasCycleParam;
    int speedHash;
    int cycleHash;

    Vector3 lastMeasuredPos;
    Vector3 lastKnownPos;
    Vector3 searchTarget;
    float timeSinceSeen;
    float repathTimer;
    float patrolWaitTimer;
    float patrolStallTimer;
    float searchTimer;
    int booksCollected;
    Vector3 searchCenter;
    float searchRadius;
    float stepDistanceAccum;
    int lastStepIndex = -1;
    CabinetController targetCabinet;
    float sawPlayerRecentTimer;
    float searchVoiceCooldown = 4f;
    float spottedVoiceCooldown;
    bool lostSightTauntPlayed;

    public AIState CurrentState => state;
    public float TimeSinceSeen => timeSinceSeen;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        reusablePath = new NavMeshPath();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);

        if (animator != null)
        {
            AnimatorControllerParameter[] parameters = animator.parameters;
            if (!string.IsNullOrEmpty(speedParameter))
            {
                speedHash = Animator.StringToHash(speedParameter);
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].nameHash == speedHash && parameters[i].type == AnimatorControllerParameterType.Float)
                    {
                        hasSpeedParam = true;
                        break;
                    }
                }
            }
            if (!string.IsNullOrEmpty(cycleParameter))
            {
                cycleHash = Animator.StringToHash(cycleParameter);
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].nameHash == cycleHash && parameters[i].type == AnimatorControllerParameterType.Float)
                    {
                        hasCycleParam = true;
                        break;
                    }
                }
            }
            if (hasSpeedParam) animator.SetFloat(speedHash, 0f);
            if (hasCycleParam) animator.SetFloat(cycleHash, 0.15f);
        }

        lastMeasuredPos = transform.position;
        if (agent != null && agent.enabled && agent.isOnNavMesh)
            agent.isStopped = true;

        if (footstepSource == null) footstepSource = GetComponent<AudioSource>();
        if (footstepSource == null) footstepSource = gameObject.AddComponent<AudioSource>();
        footstepSource.playOnAwake = false;
        footstepSource.loop = false;
        footstepSource.spatialBlend = 1f;
        footstepSource.rolloffMode = AudioRolloffMode.Logarithmic;
        footstepSource.minDistance = 2.5f;
        footstepSource.maxDistance = 28f;
        footstepSource.dopplerLevel = 0f;

        EnsureVoiceSource();
    }

    void EnsureVoiceSource()
    {
        if (voiceSource == null || voiceSource == footstepSource)
        {
            AudioSource[] sources = GetComponents<AudioSource>();
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i] != null && sources[i] != footstepSource)
                {
                    voiceSource = sources[i];
                    break;
                }
            }
            if (voiceSource == null || voiceSource == footstepSource)
                voiceSource = gameObject.AddComponent<AudioSource>();
        }
        voiceSource.playOnAwake = false;
        voiceSource.loop = false;
        voiceSource.spatialBlend = 0.80f;
        voiceSource.rolloffMode = AudioRolloffMode.Logarithmic;
        voiceSource.minDistance = 4.5f;
        voiceSource.maxDistance = 38f;
        voiceSource.dopplerLevel = 0f;
        voiceSource.ignoreListenerPause = true;
    }

    public void StopVoice()
    {
        if (voiceSource != null && voiceSource.isPlaying)
            voiceSource.Stop();
        if (voiceSource != null)
            voiceSource.spatialBlend = 0.80f;
    }

    public void SetVoicePaused(bool paused)
    {
        if (voiceSource == null) return;
        if (paused)
        {
            if (voiceSource.isPlaying) voiceSource.Pause();
        }
        else
        {
            voiceSource.UnPause();
        }
    }

    public void SetActiveAI(bool enabled)
    {
        aiActive = enabled;
        lastMeasuredPos = transform.position;

        if (agent == null) agent = GetComponent<NavMeshAgent>();
        if (agent != null)
        {
            if (enabled)
            {
                if (!agent.enabled) agent.enabled = true;
                if (!agent.isOnNavMesh) WarpToNearestNavMesh(transform.position);
                if (agent.isOnNavMesh) agent.isStopped = false;
            }
            else
            {
                if (agent.enabled && agent.isOnNavMesh)
                {
                    agent.isStopped = true;
                    agent.ResetPath();
                }
            }
        }

        if (!enabled)
        {
            targetCabinet = null;
            sawPlayerRecentTimer = 0f;
            stepDistanceAccum = 0f;
            // Let the catch voice line finish playing over the jumpscare & Game Over overlay;
            // cut off searching/spotted lines immediately when AI deactivates.
            if (voiceSource != null && voiceSource.isPlaying && voiceSource.clip != caughtVoiceClip)
                voiceSource.Stop();
            ParkAnimation();
        }
    }

    public void WarpTo(Vector3 position, Quaternion rotation)
    {
        if (agent == null) agent = GetComponent<NavMeshAgent>();
        if (agent != null && agent.enabled)
        {
            if (agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.ResetPath();
            }
            agent.enabled = false;
        }

        transform.SetPositionAndRotation(position, rotation);
        lastMeasuredPos = transform.position;
        stepDistanceAccum = 0f;
        StopVoice();
        GetComponent<MonsterArmSwing>()?.ResetMotion();

        if (agent != null)
        {
            agent.enabled = true;
            WarpToNearestNavMesh(position);
            if (agent.isOnNavMesh) agent.isStopped = !aiActive;
        }

        ParkAnimation();
    }

    public void ResetToPatrol(Vector3 position, Quaternion rotation)
    {
        state = AIState.Patrol;
        timeSinceSeen = 0f;
        patrolWaitTimer = 0f;
        patrolStallTimer = 0f;
        searchTimer = 0f;
        repathTimer = 0f;
        targetCabinet = null;
        sawPlayerRecentTimer = 0f;
        stepDistanceAccum = 0f;
        searchVoiceCooldown = Random.Range(4.5f, 8.5f);
        spottedVoiceCooldown = 0f;
        lostSightTauntPlayed = false;
        StopVoice();
        ResetBookPressure();
        WarpTo(position, rotation);
        if (aiActive) PickRandomPatrolPoint();
    }

    /// <summary>
    /// Called on every book pickup: recenters the patrol/search area on the navmesh zone
    /// closest to the player and shrinks its radius, clamped to minSearchRadius.
    /// With zero books the area is disabled and patrol keeps using patrolBounds.
    /// </summary>
    public void ApplyBookPressure(Vector3 aroundPlayer, int collectedBooks)
    {
        booksCollected = Mathf.Max(0, collectedBooks);
        if (booksCollected == 0)
        {
            ResetBookPressure();
            return;
        }

        float t = Mathf.Clamp01(booksCollected / 11f);
        searchRadius = Mathf.Lerp(maxSearchRadius, minSearchRadius, t);

        searchCenter = aroundPlayer;
        if (NavMesh.SamplePosition(aroundPlayer, out NavMeshHit hit, 8f, NavMesh.AllAreas))
            searchCenter = hit.position;
        else
            searchCenter.y = transform.position.y;

        if (aiActive && state == AIState.Patrol)
            PickRandomPatrolPoint();
    }

    void ResetBookPressure()
    {
        booksCollected = 0;
        searchRadius = 0f;
    }

    void WarpToNearestNavMesh(Vector3 pos)
    {
        if (agent == null || !agent.enabled) return;
        if (NavMesh.SamplePosition(pos, out NavMeshHit hit, 8f, NavMesh.AllAreas))
            agent.Warp(hit.position);
    }

    void ParkAnimation()
    {
        if (animator != null)
        {
            if (hasSpeedParam) animator.SetFloat(speedHash, 0f);
            if (hasCycleParam) animator.SetFloat(cycleHash, 0.15f);
        }
    }

    void Update()
    {
        if (!aiActive)
        {
            ParkAnimation();
            return;
        }

        GameManager gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying)
        {
            if (agent != null && agent.enabled && agent.isOnNavMesh) agent.isStopped = true;
            ParkAnimation();
            return;
        }

        if (agent != null && agent.enabled && agent.isOnNavMesh && agent.isStopped)
            agent.isStopped = false;

        if (player == null) player = Object.FindFirstObjectByType<PlayerController>();
        if (player == null) return;

        if (player.IsDying)
        {
            if (agent != null && agent.enabled && agent.isOnNavMesh) agent.isStopped = true;
            ParkAnimation();
            return;
        }

        float dt = Time.deltaTime;
        Vector3 measuredDelta = transform.position - lastMeasuredPos;
        measuredDelta.y = 0f;
        float actualSpeed = dt > 0.0001f ? Mathf.Min(measuredDelta.magnitude / dt, 20f) : 0f;
        lastMeasuredPos = transform.position;

        float dist = Vector3.Distance(transform.position, player.transform.position);
        bool canSee = CanSeePlayer(dist);
        AIState prevState = state;
        float prevTimeSinceSeen = timeSinceSeen;

        if (searchVoiceCooldown > 0f) searchVoiceCooldown = Mathf.Max(0f, searchVoiceCooldown - dt);
        if (spottedVoiceCooldown > 0f) spottedVoiceCooldown = Mathf.Max(0f, spottedVoiceCooldown - dt);

        if (canSee)
        {
            state = AIState.Chase;
            timeSinceSeen = 0f;
            sawPlayerRecentTimer = 1.6f;
            lastKnownPos = player.transform.position;
            targetCabinet = null;
            lostSightTauntPlayed = false;

            // Case 2: Sees the player ("I see you! Run! You can't outrun me!...")
            bool newlySpotted = prevState == AIState.Patrol || prevTimeSinceSeen >= 2.5f;
            if (newlySpotted || spottedVoiceCooldown <= 0f)
                PlaySpottedVoice(newlySpotted);
        }
        else
        {
            if (sawPlayerRecentTimer > 0f)
                sawPlayerRecentTimer = Mathf.Max(0f, sawPlayerRecentTimer - dt);

            // Granny-style cabinet check: if SawRunner saw the player enter/hide in a cabinet,
            // lock onto that cabinet, rush to its front, and yank the door open.
            UpdateCabinetPursuit(gm, dt);

            if (targetCabinet == null && state == AIState.Chase)
            {
                timeSinceSeen += dt;

                // Case 1a: Lost sight during a chase -> actively looking for the hiding/fleeing player
                if (!lostSightTauntPlayed && timeSinceSeen >= 1.6f)
                {
                    lostSightTauntPlayed = true;
                    PlaySearchingVoice(true);
                }

                if (timeSinceSeen >= loseSightSeconds)
                {
                    state = AIState.Patrol;
                    patrolWaitTimer = 0.25f;
                    patrolStallTimer = 0f;
                    lostSightTauntPlayed = false;
                }
            }
            else if (targetCabinet == null && state == AIState.Patrol)
            {
                // Case 1b: Patrolling / stalking corridors within hearing range of the player
                if (dist <= 34f && searchVoiceCooldown <= 0f)
                    PlaySearchingVoice(false);
            }
        }

        UpdateNavigation(dt, canSee, actualSpeed);
        UpdateAnimator(actualSpeed);
        UpdateFootsteps(actualSpeed, dt);
        TryCatch(dist);
    }

    void PlaySearchingVoice(bool lostSightSearch)
    {
        if (searchingVoiceClip == null) return;
        EnsureVoiceSource();
        if (voiceSource.isPlaying) return;

        voiceSource.spatialBlend = 0.80f;
        voiceSource.pitch = 1f;
        voiceSource.volume = voiceVolume;
        voiceSource.clip = searchingVoiceClip;
        voiceSource.Play();
        searchVoiceCooldown = lostSightSearch
            ? searchingVoiceClip.length + Random.Range(7f, 12f)
            : searchingVoiceClip.length + Random.Range(12f, 20f);
    }

    void PlaySpottedVoice(bool interruptSearch)
    {
        if (spottedVoiceClip == null) return;
        EnsureVoiceSource();

        if (voiceSource.isPlaying)
        {
            if (voiceSource.clip == caughtVoiceClip || voiceSource.clip == spottedVoiceClip)
                return;
            if (!interruptSearch)
                return;
            voiceSource.Stop();
        }

        voiceSource.spatialBlend = 0.80f;
        voiceSource.pitch = 1f;
        voiceSource.volume = voiceVolume;
        voiceSource.clip = spottedVoiceClip;
        voiceSource.Play();
        spottedVoiceCooldown = spottedVoiceClip.length + Random.Range(8f, 14f);
        searchVoiceCooldown = Mathf.Max(searchVoiceCooldown, spottedVoiceClip.length + 6f);
    }

    void PlayCaughtVoice()
    {
        if (caughtVoiceClip == null) return;
        EnsureVoiceSource();
        if (voiceSource.isPlaying)
            voiceSource.Stop();

        voiceSource.spatialBlend = 0f;
        voiceSource.pitch = 1f;
        voiceSource.volume = 1f;
        voiceSource.clip = caughtVoiceClip;
        voiceSource.Play();
    }

    void UpdateCabinetPursuit(GameManager gm, float dt)
    {
        if (targetCabinet != null)
        {
            // Abort if the player already stepped out of this cabinet
            if (!player.IsHidden && !targetCabinet.IsPlayerInside)
            {
                targetCabinet = null;
                return;
            }

            state = AIState.Chase;
            timeSinceSeen = 0f;
            lastKnownPos = targetCabinet.FrontStandPosition;

            Vector3 toFront = targetCabinet.FrontStandPosition - transform.position;
            toFront.y = 0f;
            Vector3 toCenter = targetCabinet.transform.position - transform.position;
            toCenter.y = 0f;

            if (toFront.magnitude <= 1.35f || toCenter.magnitude <= 1.95f)
            {
                if (toCenter.sqrMagnitude > 0.001f)
                    transform.rotation = Quaternion.LookRotation(toCenter.normalized);
                targetCabinet.ForceOpenByChaser();
                targetCabinet = null;
                sawPlayerRecentTimer = 0f;
                lastKnownPos = player.transform.position;
            }
            return;
        }

        // Detect whether the player just hid inside a cabinet while SawRunner was watching
        CabinetController occupiedCab = player.CurrentCabinet;
        if (occupiedCab == null && gm != null && gm.cabinets != null)
        {
            for (int i = 0; i < gm.cabinets.Length; i++)
            {
                CabinetController cab = gm.cabinets[i];
                if (cab != null && cab.IsPlayerInside && !cab.isOpen)
                {
                    occupiedCab = cab;
                    break;
                }
            }
        }

        if (occupiedCab == null) return;

        bool witnessedEntry = sawPlayerRecentTimer > 0f &&
                              CanSeeWorldPoint(occupiedCab.FrontStandPosition + Vector3.up * 1.15f);
        if (witnessedEntry)
        {
            targetCabinet = occupiedCab;
            state = AIState.Chase;
            timeSinceSeen = 0f;
            lastKnownPos = occupiedCab.FrontStandPosition;
            PlaySpottedVoice(true);
            gm?.ShowToast("He saw you enter the cabinet!");
        }
    }

    bool CanSeeWorldPoint(Vector3 worldPoint)
    {
        float dist = Vector3.Distance(transform.position, worldPoint);
        if (dist > awarenessRange) return false;

        Vector3 toPoint = worldPoint - transform.position;
        toPoint.y = 0f;
        if (dist > proximitySenseRange && toPoint.sqrMagnitude > 0.01f)
        {
            float angle = Vector3.Angle(transform.forward, toPoint.normalized);
            if (angle > fovAngle * 0.55f) return false;
        }

        Vector3 from = transform.position + Vector3.up * 1.45f;
        if (!Physics.Linecast(from, worldPoint, out RaycastHit hit, ~0, QueryTriggerInteraction.Ignore))
            return true;

        if (hit.collider == null) return true;
        Transform ht = hit.collider.transform;
        if (ht.IsChildOf(transform)) return true;
        if (player != null && ht.IsChildOf(player.transform)) return true;
        if (hit.collider.GetComponentInParent<CabinetController>() != null) return true;
        return false;
    }

    void UpdateFootsteps(float actualSpeed, float dt)
    {
        if (footstepSource == null || footstepClips == null || footstepClips.Length == 0) return;
        if (actualSpeed < 0.35f)
        {
            stepDistanceAccum = Mathf.Min(stepDistanceAccum, stepDistance * 0.5f);
            return;
        }

        stepDistanceAccum += actualSpeed * dt;
        if (stepDistanceAccum < stepDistance) return;
        stepDistanceAccum -= stepDistance;

        int idx = Random.Range(0, footstepClips.Length);
        if (footstepClips.Length > 1 && idx == lastStepIndex)
            idx = (idx + 1) % footstepClips.Length;
        lastStepIndex = idx;

        AudioClip clip = footstepClips[idx];
        if (clip == null) return;

        bool chasing = state == AIState.Chase || targetCabinet != null;
        footstepSource.pitch = Random.Range(0.95f, 1.05f) * (chasing ? 1.05f : 1.0f);
        footstepSource.PlayOneShot(clip, chasing ? chaseStepVolume : patrolStepVolume);
    }

    void UpdateNavigation(float dt, bool canSee, float actualSpeed)
    {
        if (agent == null || !agent.enabled || !agent.isOnNavMesh) return;

        if (state == AIState.Chase)
        {
            agent.acceleration = 16f;
            if (targetCabinet != null)
            {
                agent.speed = chaseSpeed;
                repathTimer -= dt;
                if (repathTimer <= 0f)
                {
                    repathTimer = repathInterval;
                    Vector3 dest = targetCabinet.FrontStandPosition;
                    if (NavMesh.SamplePosition(dest, out NavMeshHit hit, 2.5f, NavMesh.AllAreas))
                        agent.SetDestination(hit.position);
                    else
                        agent.SetDestination(dest);
                }
            }
            else if (canSee)
            {
                agent.speed = chaseSpeed;
                repathTimer -= dt;
                if (repathTimer <= 0f)
                {
                    repathTimer = repathInterval;
                    agent.SetDestination(player.transform.position);
                }
            }
            else
            {
                float distToLast = Vector3.Distance(transform.position, lastKnownPos);
                if (distToLast > 1.8f)
                {
                    agent.speed = chaseSpeed;
                    repathTimer -= dt;
                    if (repathTimer <= 0f)
                    {
                        repathTimer = repathInterval;
                        agent.SetDestination(lastKnownPos);
                    }
                }
                else
                {
                    agent.speed = searchSpeed;
                    searchTimer -= dt;
                    if (searchTimer <= 0f || (!agent.pathPending && agent.remainingDistance <= 0.9f))
                    {
                        searchTimer = 2.0f;
                        Vector2 offset = Random.insideUnitCircle * 6.5f;
                        Vector3 candidate = lastKnownPos + new Vector3(offset.x, 0f, offset.y);
                        if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 3.5f, NavMesh.AllAreas))
                        {
                            searchTarget = hit.position;
                            agent.SetDestination(searchTarget);
                        }
                    }
                }
            }
        }
        else
        {
            agent.speed = walkSpeed;
            agent.acceleration = 7f;

            if (patrolWaitTimer > 0f)
            {
                patrolWaitTimer -= dt;
                if (patrolWaitTimer <= 0f) PickRandomPatrolPoint();
                return;
            }

            if (actualSpeed > 0.35f) patrolStallTimer = 0f;
            else patrolStallTimer += dt;

            if ((!agent.pathPending && (!agent.hasPath || agent.remainingDistance <= 0.9f)) || patrolStallTimer >= 10f)
            {
                patrolWaitTimer = Random.Range(0.4f, 1.1f);
                patrolStallTimer = 0f;
            }
        }
    }

    void PickRandomPatrolPoint()
    {
        if (agent == null || !agent.enabled || !agent.isOnNavMesh) return;

        Vector3 min = patrolBounds.min;
        Vector3 max = patrolBounds.max;
        NavMeshPath path = reusablePath ?? (reusablePath = new NavMeshPath());

        if (booksCollected > 0)
        {
            for (int i = 0; i < 24; i++)
            {
                Vector2 offset = Random.insideUnitCircle * Mathf.Max(2f, searchRadius);
                Vector3 candidate = searchCenter + new Vector3(offset.x, 0f, offset.y);
                if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 4f, NavMesh.AllAreas) &&
                    agent.CalculatePath(hit.position, path) && path.status == NavMeshPathStatus.PathComplete)
                {
                    agent.SetDestination(hit.position);
                    patrolStallTimer = 0f;
                    return;
                }
            }
        }

        for (int i = 0; i < 18; i++)
        {
            Vector3 randomPos = new Vector3(
                Random.Range(min.x, max.x),
                Random.Range(min.y, max.y),
                Random.Range(min.z, max.z));

            if (NavMesh.SamplePosition(randomPos, out NavMeshHit hit, 6f, NavMesh.AllAreas))
            {
                if (i < 12 && Vector3.Distance(transform.position, hit.position) < 12f)
                    continue;

                if (agent.CalculatePath(hit.position, path) && path.status == NavMeshPathStatus.PathComplete)
                {
                    agent.SetDestination(hit.position);
                    patrolStallTimer = 0f;
                    return;
                }
            }
        }
    }

    void UpdateAnimator(float actualSpeed)
    {
        if (animator == null) return;
        if (hasSpeedParam)
            animator.SetFloat(speedHash, Mathf.Clamp01(actualSpeed / 0.4f));
        if (hasCycleParam && clipGroundSpeed > 0.01f)
            animator.SetFloat(cycleHash, Mathf.Clamp(actualSpeed / clipGroundSpeed, 0.15f, 1.5f));
    }

    bool CanSeePlayer(float distance)
    {
        if (player == null || player.IsHidden || player.IsDying) return false;
        if (distance > awarenessRange) return false;

        Vector3 toPlayer = player.transform.position - transform.position;
        toPlayer.y = 0f;
        if (distance > proximitySenseRange && toPlayer.sqrMagnitude > 0.01f)
        {
            float angle = Vector3.Angle(transform.forward, toPlayer.normalized);
            if (angle > fovAngle * 0.5f) return false;
        }

        return HasClearLineToPlayer();
    }

    void TryCatch(float distance)
    {
        if (player == null || player.IsHidden || player.IsDying) return;
        if (distance > catchRange) return;
        if (!HasClearLineToPlayer()) return;
        PlayCaughtVoice();
        player.TriggerDeath(transform);
    }

    bool HasClearLineToPlayer()
    {
        if (player == null) return false;
        Vector3 from = transform.position + Vector3.up * 1.45f;
        Vector3 to = player.transform.position + Vector3.up * 1.25f;

        if (!Physics.Linecast(from, to, out RaycastHit hit, ~0, QueryTriggerInteraction.Ignore))
            return true;

        if (hit.collider == null) return true;
        Transform ht = hit.collider.transform;
        if (ht.IsChildOf(transform)) return true;
        if (ht.IsChildOf(player.transform)) return true;
        return false;
    }
}
