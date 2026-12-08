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

    NavMeshAgent agent;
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

    public AIState CurrentState => state;
    public float TimeSinceSeen => timeSinceSeen;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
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
            ParkAnimation();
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

        if (canSee)
        {
            state = AIState.Chase;
            timeSinceSeen = 0f;
            lastKnownPos = player.transform.position;
        }
        else if (state == AIState.Chase)
        {
            timeSinceSeen += dt;
            if (timeSinceSeen >= loseSightSeconds)
            {
                state = AIState.Patrol;
                patrolWaitTimer = 0.25f;
                patrolStallTimer = 0f;
            }
        }

        UpdateNavigation(dt, canSee, actualSpeed);
        UpdateAnimator(actualSpeed);
        TryCatch(dist);
    }

    void UpdateNavigation(float dt, bool canSee, float actualSpeed)
    {
        if (agent == null || !agent.enabled || !agent.isOnNavMesh) return;

        if (state == AIState.Chase)
        {
            agent.acceleration = 16f;
            if (canSee)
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
        NavMeshPath path = new NavMeshPath();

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
        if (hit.collider.GetComponentInParent<SawRunnerAI>() != null) return true;
        if (hit.collider.GetComponentInParent<PlayerController>() != null) return true;
        return false;
    }
}
