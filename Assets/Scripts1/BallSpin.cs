using UnityEngine;

// Attach to the ball. Turns it around its own Y axis,
// and beats at the start of each idle wave after J.
public class BallSpin : MonoBehaviour
{
    [Tooltip("Degrees per second (negative = other direction)")]
    public float speed = 20f;

    [Tooltip("How much the ball swells in the idle wave after J (0.05 = +5%)")]
    [Range(0f, 0.5f)] public float pulseAmount = 0.05f;

    Vector3 baseScale;

    void Start()
    {
        baseScale = transform.localScale;
    }

    void Update()
    {
        transform.Rotate(0f, speed * SpinController.Activity * Time.deltaTime, 0f, Space.Self);

        // The ball beats first, then the wave ripples out through the rings
        float w = SpinController.PulseWeight;
        float pulse = w > 0f ? pulseAmount * SpinController.Pulse(-1f) * w : 0f;
        transform.localScale = baseScale * (1f + pulse);
    }
}