using UnityEngine;

public class JarvisOrbRingRotation : MonoBehaviour
{
    [System.Serializable]
    public class Ring
    {
        [Tooltip("Drag a ring GameObject here. Never assign the core sphere.")]
        public Transform ring;

        [Tooltip("Local axis of rotation.")]
        public Vector3 rotationAxis = Vector3.up;

        [Tooltip("Rotation speed in degrees per second.")]
        public float speed = 15f;

        [Tooltip("Reverse the rotation direction.")]
        public bool reverse = false;
    }

    [Header("JARVIS Orb Rings")]
    [SerializeField] private Ring[] rings;

    [Header("Animation")]
    [SerializeField] private bool animate = true;
    [SerializeField] private float globalSpeedMultiplier = 1f;

    private void Update()
    {
        if (!animate || rings == null)
            return;

        foreach (Ring item in rings)
        {
            if (item == null || item.ring == null)
                continue;

            Vector3 axis = item.rotationAxis.normalized;

            if (axis.sqrMagnitude < 0.001f)
                continue;

            float direction = item.reverse ? -1f : 1f;
            float angle = item.speed * globalSpeedMultiplier
                          * direction * Time.deltaTime;

            item.ring.Rotate(axis, angle, Space.Self);
        }
    }

    public void SetAnimation(bool enabled)
    {
        animate = enabled;
    }

    public void SetSpeedMultiplier(float multiplier)
    {
        globalSpeedMultiplier = Mathf.Max(0f, multiplier);
    }
}
