using UnityEngine;

namespace NanadeTestStuff
{
    [RequireComponent(typeof(Renderer))]
    public sealed class NanadeOrbCore : MonoBehaviour
    {
        [Range(0f, 0.5f)] public float listeningBreath = 0.055f;
        [Range(0f, 0.5f)] public float speakingBreath = 0.11f;
        [Min(0.1f)] public float breathCyclesPerSecond = 1.1f;
        public Color idleColor = new Color(0.14f, 0.44f, 0.96f);
        public Color listeningColor = new Color(0.20f, 0.62f, 1f);
        public Color thinkingColor = new Color(0.62f, 0.38f, 1f);
        public Color speakingColor = new Color(0.25f, 0.92f, 0.78f);
        [Tooltip("Soft aura sphere; found by name under the orb when empty.")]
        public Transform aura;

        private Vector3 auraBaseScale;
        private Vector3 auraBasePosition;
        private float auraMerge;

        private NanadeOrbController controller;
        private NanadeOrbPlacement placement;
        private Vector3 baseScale;
        private Vector3 basePosition;
        private Renderer targetRenderer;
        private Material runtimeMaterial;
        private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        private void Awake()
        {
            baseScale = transform.localScale;
            basePosition = transform.localPosition;
            controller = GetComponentInParent<NanadeOrbController>();
            placement = GetComponentInParent<NanadeOrbPlacement>();
            targetRenderer = GetComponent<Renderer>();
            runtimeMaterial = targetRenderer.material;

            if (aura == null && controller != null)
            {
                aura = controller.transform.Find("Soft Aura");
            }
            if (aura != null)
            {
                auraBaseScale = aura.localScale;
                auraBasePosition = aura.localPosition;
            }
        }

        private void Update()
        {
            if (controller == null)
            {
                return;
            }

            float breath;
            if (controller.State == NanadeOrbState.Listening)
            {
                breath = listeningBreath * (0.5f + 0.5f * Mathf.Sin(Time.time * Mathf.PI * 2f * breathCyclesPerSecond));
            }
            else if (controller.State == NanadeOrbState.Speaking)
            {
                float ripple = controller.GetSpeakingRipple();
                float sustain = controller.SpeakingEnergy;
                breath = sustain * speakingBreath * 1.1f
                         + ripple * controller.rippleCenterBoost;
                breath *= controller.SpeakingProgress;
            }
            else if (controller.State == NanadeOrbState.Thinking)
            {
                breath = 0f;
            }
            else
            {
                breath = 0.018f * Mathf.Sin(Time.time * Mathf.PI * 0.65f);
            }

            Vector3 scale = baseScale * (1f + breath);
            Vector3 position = basePosition;

            if (controller.State == NanadeOrbState.Thinking)
            {
                float bounceHeight = placement != null
                    ? placement.GetCurrentHeightAboveSurfaceInLocalSpace(transform.parent)
                    : GetWorldHeightInLocalSpace();
                float phase = Mathf.Repeat(
                    controller.ThinkingTime,
                    Mathf.Max(controller.thinkingDropletCycle, 0.1f));
                float normalized = phase / Mathf.Max(controller.thinkingDropletCycle, 0.1f);

                float fall;
                float squash;
                float stretch;

                if (normalized < 0.46f)
                {
                    float t = normalized / 0.46f;
                    float eased = t * t * (3f - 2f * t);
                    fall = Mathf.Lerp(-0.02f, -bounceHeight, eased);
                    float fallStretch = Mathf.Sin(t * Mathf.PI) * controller.thinkingDropletStretch;
                    stretch = fallStretch;
                    squash = 0f;
                }
                else if (normalized < 0.58f)
                {
                    float t = (normalized - 0.46f) / 0.12f;
                    fall = Mathf.Lerp(
                        -bounceHeight,
                        -bounceHeight + controller.thinkingDropletImpact,
                        t);
                    stretch = 0f;
                    squash = Mathf.Sin(t * Mathf.PI);
                }
                else if (normalized < 0.78f)
                {
                    float t = (normalized - 0.58f) / 0.20f;
                    float eased = 1f - (1f - t) * (1f - t);
                    fall = Mathf.Lerp(
                        -bounceHeight + controller.thinkingDropletImpact,
                        bounceHeight * 0.42f,
                        eased);
                    stretch = Mathf.Sin(t * Mathf.PI) * controller.thinkingDropletStretch * 0.55f;
                    squash = Mathf.Sin(t * Mathf.PI) * 0.18f;
                }
                else
                {
                    float t = (normalized - 0.78f) / 0.22f;
                    float eased = t * t * (3f - 2f * t);
                    fall = Mathf.Lerp(bounceHeight * 0.42f, 0f, eased);
                    stretch = 0f;
                    squash = Mathf.Sin(t * Mathf.PI) * 0.08f;
                }

                position.y += fall;
                scale.x *= 1f + stretch + squash * 0.55f;
                scale.z *= 1f + stretch + squash * 0.55f;
                scale.y *= 1f - stretch * 0.72f - squash;
            }

            transform.localScale = Vector3.Lerp(transform.localScale, scale, 1f - Mathf.Exp(-Time.deltaTime * 12f));
            transform.localPosition = Vector3.Lerp(transform.localPosition, position, 1f - Mathf.Exp(-Time.deltaTime * 12f));

            if (aura != null)
            {
                float mergeTarget = controller.State == NanadeOrbState.Thinking ? 1f : 0f;
                auraMerge = Mathf.Lerp(auraMerge, mergeTarget, 1f - Mathf.Exp(-Time.deltaTime * 7f));
                float follow = Mathf.SmoothStep(0f, 1f, auraMerge);
                aura.localScale = Vector3.Lerp(auraBaseScale, transform.localScale * 0.9f, follow);
                aura.localPosition = Vector3.Lerp(auraBasePosition, transform.localPosition, follow);
            }

            Color targetColor = controller.State switch
            {
                NanadeOrbState.Listening => listeningColor,
                NanadeOrbState.Thinking => thinkingColor,
                NanadeOrbState.Speaking => speakingColor,
                _ => idleColor
            };
            runtimeMaterial.color = Color.Lerp(runtimeMaterial.color, targetColor, 1f - Mathf.Exp(-Time.deltaTime * 7f));
            if (runtimeMaterial.HasProperty(BaseColor))
            {
                runtimeMaterial.SetColor(BaseColor, runtimeMaterial.color);
            }
            if (runtimeMaterial.HasProperty(EmissionColor))
            {
                runtimeMaterial.SetColor(EmissionColor, runtimeMaterial.color * 1.8f);
            }
        }

        private float GetWorldHeightInLocalSpace()
        {
            float worldHeight = Mathf.Max(0f, controller.transform.position.y);
            Vector3 heightVector = Vector3.up * worldHeight;
            return transform.parent != null
                ? transform.parent.InverseTransformVector(heightVector).magnitude
                : worldHeight;
        }

        private void OnDestroy()
        {
            if (runtimeMaterial != null)
            {
                Destroy(runtimeMaterial);
            }
        }
    }
}
