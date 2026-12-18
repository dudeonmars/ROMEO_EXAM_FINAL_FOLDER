using System.Collections.Generic;
using UnityEngine;

// Attach to each ear. Place the ears where you want them in the editor, at full size.
// The ear is built BY the rings: it grows and fades in as its rings fly into it,
// and shrinks/fades away again as they fly back out. It "gulps" each time a ring lands.
// Parent the ears to Romeo, NOT the spinning ball.
// For the fade: ear material Surface Type = Transparent, Alpha Clipping OFF.
public class EarPop : MonoBehaviour
{
    [Tooltip("Ear id. Rings alternate between ear 0 and ear 1")]
    public int side = 0;

    [Tooltip("How much the ear swells when a ring lands in it (0.25 = +25%)")]
    [Range(0f, 1f)] public float gulpAmount = 0.25f;

    [Tooltip("How long each gulp lasts")]
    public float gulpTime = 0.25f;

    [Tooltip("How bouncy the ear grows (0 = none)")]
    [Range(0f, 3f)] public float overshoot = 1f;

    [Tooltip("Fade the ear's opacity in/out (needs a transparent material)")]
    public bool fade = true;

    static readonly List<EarPop> all = new List<EarPop>();

    public static EarPop ForSide(int side)
    {
        foreach (var e in all) if (e.side == side) return e;
        return all.Count > 0 ? all[0] : null;
    }

    Vector3 fullScale;
    Renderer[] renderers;
    Material[] materials;
    int colorId;
    float lastAlpha = -1f;
    bool visible = true;

    void OnEnable()  { if (!all.Contains(this)) all.Add(this); }
    void OnDisable() { all.Remove(this); }

    void Awake()
    {
        fullScale = transform.localScale;
        renderers = GetComponentsInChildren<Renderer>();
        materials = new Material[renderers.Length];
        for (int i = 0; i < renderers.Length; i++)
            materials[i] = renderers[i].material; // per-ear instance

        colorId = (materials.Length > 0 && materials[0].HasProperty("_BaseColor"))
            ? Shader.PropertyToID("_BaseColor")
            : Shader.PropertyToID("_Color");

        transform.localScale = Vector3.zero;
        SetVisible(false);
    }

    void Start()
    {
        if (!fade) return;
        foreach (var m in materials)
            if (m.renderQueue < 3000 || m.IsKeywordEnabled("_ALPHATEST_ON"))
                Debug.LogWarning($"[EarPop] '{name}' material '{m.name}' can't fade: " +
                                 "set Surface Type = Transparent and turn Alpha Clipping OFF.", this);
    }

    void Update()
    {
        // How much of "my" rings is inside me (0..1)
        float amount = 0f;
        int n = 0;
        foreach (var ring in RingSpin.All)
        {
            if (ring.EarSide() != side) continue;
            amount += ring.InAmount;
            n++;
        }
        amount = n > 0 ? amount / n : 0f;

        // Grow with the rings, plus a gulp when one lands
        float s = amount <= 0f ? 0f : SpinController.EaseOutBack(amount, overshoot);
        s *= 1f + gulpAmount * Gulp();

        transform.localScale = fullScale * s;
        if (fade) ApplyAlpha(Mathf.SmoothStep(0f, 1f, amount));
        SetVisible(s > 0.001f);
    }

    // Sum of short bumps, one for each ring that lands in this ear
    float Gulp()
    {
        var phase = SpinController.Current;
        if (phase != SpinController.Phase.Shrinking && phase != SpinController.Phase.Ears) return 0f;

        float total = 0f;
        foreach (var ring in RingSpin.All)
        {
            if (ring.EarSide() != side) continue;
            float landsAt = ring.WaveIndex() * SpinController.WaveDelay + SpinController.ShrinkTime * 0.85f;
            float t = SpinController.ShrinkElapsed - landsAt;
            if (t > 0f && t < gulpTime)
            {
                float x = Mathf.Sin(Mathf.PI * t / gulpTime);
                total += x * x;
            }
        }
        return total;
    }

    void ApplyAlpha(float a)
    {
        if (Mathf.Approximately(a, lastAlpha)) return;
        lastAlpha = a;
        foreach (var m in materials)
        {
            if (!m.HasProperty(colorId)) continue;
            Color c = m.GetColor(colorId);
            c.a = a;
            m.SetColor(colorId, c);
        }
    }

    void SetVisible(bool v)
    {
        if (v == visible) return;
        visible = v;
        foreach (var r in renderers) r.enabled = v;
    }

    void OnDestroy()
    {
        if (materials == null) return;
        foreach (var m in materials) if (m != null) Destroy(m);
    }
}