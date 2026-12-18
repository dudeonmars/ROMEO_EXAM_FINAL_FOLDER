using UnityEngine;

namespace NanadeTestStuff
{
    [RequireComponent(typeof(Renderer))]
    public sealed class NanadeOrbEar : MonoBehaviour
    {
        [Range(0, 1)] public int earIndex;
        [Range(0f, 1f)] public float overshoot = 0.18f;

        private NanadeOrbController controller;
        private Vector3 baseScale;
        private Vector3 basePosition;
        private Renderer earRenderer;
        private Material earMaterial;

        private void Awake()
        {
            baseScale = transform.localScale;
            basePosition = transform.localPosition;
            earRenderer = GetComponent<Renderer>();
            earMaterial = earRenderer.material;
            controller = GetComponentInParent<NanadeOrbController>();
        }

        private void Update()
        {
            if (controller == null)
            {
                return;
            }

            float amount = 0f;
            int count = 0;
            foreach (NanadeOrbRing ring in controller.Rings)
            {
                if (ring.earIndex != earIndex)
                {
                    continue;
                }

                amount += 1f - controller.ListeningProgress;
                count++;
            }

            amount = count > 0 ? amount / count : 0f;
            amount = Mathf.Clamp01(amount);
            float eased = Mathf.SmoothStep(0f, 1f, amount);
            float bounce = eased > 0f
                ? 1f + overshoot * Mathf.Sin(eased * Mathf.PI)
                : 0f;

            transform.localScale = baseScale * bounce * eased;
            transform.localPosition = Vector3.Lerp(Vector3.zero, basePosition, eased);
            if (controller.State == NanadeOrbState.Thinking)
            {
                transform.localScale = Vector3.Lerp(
                    transform.localScale,
                    Vector3.zero,
                    controller.ThinkingProgress);
            }
            earRenderer.enabled = eased > 0.01f;

            if (earMaterial.HasProperty("_BaseColor"))
            {
                Color color = earMaterial.GetColor("_BaseColor");
                color.a = eased;
                earMaterial.SetColor("_BaseColor", color);
            }
        }

        private void OnDestroy()
        {
            if (earMaterial != null)
            {
                Destroy(earMaterial);
            }
        }
    }
}
