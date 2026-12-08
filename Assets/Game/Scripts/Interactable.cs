using UnityEngine;

/// <summary>
/// Base class for world objects the player can aim at and interact with using [E].
/// </summary>
public abstract class Interactable : MonoBehaviour
{
    public string prompt = "Interact";

    public virtual string Prompt => prompt;

    public abstract void Interact(PlayerController player);
}
