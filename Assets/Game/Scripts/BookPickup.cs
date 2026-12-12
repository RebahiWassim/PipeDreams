using UnityEngine;

/// <summary>
/// Collectible book (1 of 11). Collecting hides only the book visual + collider
/// so it disappears off the table, increments GameManager's count, and saves a checkpoint.
/// </summary>
public class BookPickup : Interactable
{
    public int bookIndex;
    public Transform visualRoot;
    public Collider pickupCollider;
    public float bobSpeed = 2.0f;
    public float bobAmplitude = 0.025f;

    Vector3 baseVisualLocalPos;
    bool initialized;
    bool collected;
    int cachedPromptCount = -1;
    string cachedPrompt = "Pick up Book (0/11)";

    public bool IsCollected => collected;

    void Awake()
    {
        prompt = "Pick up Book";
        CacheRefs();
    }

    void CacheRefs()
    {
        if (initialized) return;
        initialized = true;
        if (visualRoot == null && transform.childCount > 0)
            visualRoot = transform.GetChild(0);
        if (visualRoot != null)
            baseVisualLocalPos = visualRoot.localPosition;
        if (pickupCollider == null)
            pickupCollider = GetComponent<Collider>();
    }

    void Update()
    {
        if (collected || visualRoot == null) return;
        float bob = Mathf.Sin(Time.time * bobSpeed + bookIndex * 0.7f) * bobAmplitude;
        visualRoot.localPosition = baseVisualLocalPos + new Vector3(0f, bob, 0f);
    }

    public override string Prompt
    {
        get
        {
            int count = GameManager.Instance != null ? GameManager.Instance.CollectedBooks : 0;
            if (count != cachedPromptCount)
            {
                cachedPromptCount = count;
                cachedPrompt = $"Pick up Book ({count}/11)";
            }
            return cachedPrompt;
        }
    }

    public override void Interact(PlayerController player)
    {
        if (collected) return;
        CacheRefs();
        collected = true;
        if (visualRoot != null) visualRoot.gameObject.SetActive(false);
        if (pickupCollider != null) pickupCollider.enabled = false;
        if (GameManager.Instance != null)
            GameManager.Instance.CollectBook(bookIndex);
    }

    public void ResetBook(bool isCollected)
    {
        CacheRefs();
        collected = isCollected;
        if (visualRoot != null)
        {
            visualRoot.localPosition = baseVisualLocalPos;
            visualRoot.gameObject.SetActive(!isCollected);
        }
        if (pickupCollider != null)
            pickupCollider.enabled = !isCollected;
    }
}
