using UnityEngine;

/// <summary>
/// Small arm pump layered over the Saw Runner's walk clip. The rip's upper-arm
/// bones carry no animation channels, so without this the arms stay locked in
/// the bind pose while the legs stride.
/// </summary>
public class MonsterArmSwing : MonoBehaviour
{
    public float swingAngle = 22f;
    public float frequency = 1.5f;
    [Tooltip("Ground speed the walk clip was authored for. The pump scales down with the clip's playback rate so arms stay in step with the legs.")]
    public float referenceSpeed = 5.06f;

    Transform leftUpperArm;
    Transform rightUpperArm;
    Vector3 lastPos;
    float phase;
    float speed;

    void Awake()
    {
        Transform[] all = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            string n = all[i].name;
            if (leftUpperArm == null && n.StartsWith("Bip01 L Arm_")) leftUpperArm = all[i];
            if (rightUpperArm == null && n.StartsWith("Bip01 R Arm_")) rightUpperArm = all[i];
        }
        lastPos = transform.position;
    }

    public void ResetMotion()
    {
        lastPos = transform.position;
        speed = 0f;
    }

    void LateUpdate()
    {
        if (leftUpperArm == null && rightUpperArm == null) return;

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        Vector3 delta = transform.position - lastPos;
        lastPos = transform.position;
        delta.y = 0f;
        speed = Mathf.Lerp(speed, delta.magnitude / dt, Mathf.Clamp01(dt * 8f));

        float playback = Mathf.Clamp01(speed / Mathf.Max(0.01f, referenceSpeed));
        if (playback < 0.001f) return;
        phase += dt * Mathf.PI * 2f * frequency * playback;
        float swing = Mathf.Sin(phase) * swingAngle * playback;
        Vector3 axis = transform.right;

        if (leftUpperArm != null)
            leftUpperArm.rotation = Quaternion.AngleAxis(swing, axis) * leftUpperArm.rotation;
        if (rightUpperArm != null)
            rightUpperArm.rotation = Quaternion.AngleAxis(-swing, axis) * rightUpperArm.rotation;
    }
}
