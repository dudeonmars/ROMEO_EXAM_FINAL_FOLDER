using UnityEngine;

namespace NanadeTestStuff
{
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class NanadeOrbRing : MonoBehaviour
    {
        [Header("Motion")]
        [Min(0f)] public float degreesPerSecond = 12f;
        [Range(0f, 1f)] public float wobble = 0.12f;
        public Vector3 rotationAxis = Vector3.up;
        [Range(-1f, 1f)] public float direction = 1f;
        [Min(0)] public int ringIndex;
        [Range(0, 1)] public int earIndex;

        [Header("Listening target")]
        public Transform listeningTarget;

        [Header("Scale")]
        [Min(0f)] public float idleScale = 1f;
        [Header("Speaking halo")]
        public bool speakingHalo;
        [Range(0f, 1f)] public float speakingHaloScale = 0.72f;

        private NanadeOrbController controller;
        private Vector3 basePosition;
        private Vector3 baseScale;
        private float noiseSeed;
        private float currentListeningProgress = 1f;
        private Renderer[] haloRenderers;
        private float burstTotalDegrees;
        private float previousBurstEase;
        private int lastBurstId;

        private void Awake()
        {
            basePosition = transform.localPosition;
            baseScale = transform.localScale;
            noiseSeed = Random.value * 100f;
            haloRenderers = GetComponentsInChildren<Renderer>();
        }

        private void OnEnable()
        {
            if (controller == null)
            {
                controller = GetComponentInParent<NanadeOrbController>();
            }
            controller?.RegisterRing(this);
        }

        private void OnDisable()
        {
            controller?.UnregisterRing(this);
        }

        private void Update()
        {
            if (controller == null)
            {
                return;
            }

            foreach (Renderer renderer in haloRenderers)
            {
                if (!speakingHalo)
                {
                    renderer.enabled = true;
                }
            }

            if (speakingHalo)
            {
                UpdateSpeakingHalo();
                return;
            }

            Vector3 axis = rotationAxis.sqrMagnitude > 0.001f
                ? rotationAxis.normalized
                : Vector3.up;

            float targetListening = controller.ListeningProgress;
            currentListeningProgress = Mathf.MoveTowards(
                currentListeningProgress,
                targetListening,
                Time.deltaTime / Mathf.Max(controller.listeningDuration, 0.01f));

            Vector3 listeningPosition = listeningTarget != null
                ? transform.parent.InverseTransformPoint(listeningTarget.position)
                : basePosition;

            float transition = Mathf.SmoothStep(0f, 1f, 1f - currentListeningProgress);
            Vector3 targetPosition = Vector3.Lerp(basePosition, listeningPosition, transition);

            float scale = Mathf.Lerp(listeningScale(), 1f, currentListeningProgress);
            scale *= idleScale;

            if (controller.State == NanadeOrbState.Speaking)
            {
                float ripple = controller.GetSpeakingRipple();
                float sustain = controller.SpeakingEnergy;
                scale *= 1f
                         + sustain * 0.075f
                         + ripple * controller.rippleScaleBoost
                         * controller.SpeakingProgress;

                Camera camera = Camera.main;
                if (camera != null)
                {
                    targetPosition = basePosition;
                }
            }
            else if (controller.State == NanadeOrbState.Listening)
            {
                scale *= Mathf.Lerp(1f, 0.72f, transition);
            }
            else if (controller.State == NanadeOrbState.Thinking)
            {
                scale = Mathf.Lerp(scale, controller.thinkingRingScale, controller.ThinkingProgress);
                targetPosition = Vector3.Lerp(
                    targetPosition,
                    Vector3.zero,
                    controller.ThinkingProgress);
            }

            transform.localScale = Vector3.Lerp(
                transform.localScale,
                baseScale * scale,
                1f - Mathf.Exp(-Time.deltaTime * 12f));
            float positionSmoothing = 1f - Mathf.Exp(-Time.deltaTime * 10f);
            transform.localPosition = Vector3.Lerp(
                transform.localPosition,
                targetPosition,
                positionSmoothing);

            if (controller.State == NanadeOrbState.Speaking)
            {
                transform.localRotation = Quaternion.identity;
            }
            else
            {
                float noise = Mathf.PerlinNoise(noiseSeed, Time.time * 0.08f) * 2f - 1f;
                float speed = degreesPerSecond
                              * (1f + wobble * noise)
                              * controller.IdleActivity;
                transform.Rotate(axis, speed * direction * Time.deltaTime, Space.Self);

                if (controller.IdleBurstId != lastBurstId)
                {
                    lastBurstId = controller.IdleBurstId;
                    burstTotalDegrees = Random.Range(
                        controller.idleSpinMinTurns,
                        Mathf.Max(controller.idleSpinMinTurns, controller.idleSpinMaxTurns))
                        * 360f;
                    burstTotalDegrees += Random.Range(0f, 360f);
                    previousBurstEase = 0f;
                }
                if (controller.IsIdleBurstActive)
                {
                    float inverse = 1f - controller.IdleBurstProgress;
                    float ease = 1f - inverse * inverse * inverse;
                    transform.Rotate(
                        axis,
                        burstTotalDegrees * (ease - previousBurstEase) * direction,
                        Space.Self);
                    previousBurstEase = ease;
                }
            }

            float listeningScale()
            {
                return controller.listeningScale;
            }
        }

        private void UpdateSpeakingHalo()
        {
            bool active = controller.State == NanadeOrbState.Speaking;
            foreach (Renderer renderer in haloRenderers)
            {
                renderer.enabled = active;
            }

            if (!active)
            {
                transform.localScale = Vector3.Lerp(
                    transform.localScale,
                    Vector3.zero,
                    1f - Mathf.Exp(-Time.deltaTime * 12f));
                return;
            }

            float ripple = controller.GetSpeakingRipple();
            float sustain = controller.SpeakingEnergy;
            float scale = speakingHaloScale
                          + sustain * 0.055f
                          + ripple * controller.rippleScaleBoost;
            transform.localScale = Vector3.Lerp(
                transform.localScale,
                Vector3.one * scale,
                1f - Mathf.Exp(-Time.deltaTime * 10f));

            Camera camera = Camera.main;
            if (camera != null)
            {
                Vector3 forward = transform.parent != null
                    ? transform.parent.InverseTransformDirection(
                        (camera.transform.position - transform.parent.position).normalized)
                    : (camera.transform.position - transform.position).normalized;
                Vector3 haloPosition = new Vector3(
                    basePosition.x * 0.68f,
                    basePosition.y,
                    basePosition.z * 0.68f);
                transform.localPosition = Vector3.Lerp(
                    transform.localPosition,
                    haloPosition + forward * ripple * 0.012f,
                    1f - Mathf.Exp(-Time.deltaTime * 9f));
            }
        }
    }
}
