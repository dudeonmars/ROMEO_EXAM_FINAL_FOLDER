using System.Collections.Generic;
using UnityEngine;

// Attach to each ring.
// Spins slowly around a tilted axis; aligns and flies into the ears (K),
// flies back out in a wave and keeps pulsing (J), spins again (H).
// Rings alternate ears: inner ring -> ear 0, next -> ear 1, and so on.
public class RingSpin : MonoBehaviour
{
    [Tooltip("Degrees per second")]
    public float speed = 15f;

    [Tooltip("Leave at (0,0,0) to pick a random axis on start")]
    public Vector3 axis = Vector3.zero;

    [Tooltip("Randomize speed (+/-30%) and direction per ring")]
    public bool randomize = true;

    [Tooltip("How much the speed breathes over time (0 = constant)")]
    [Range(0f, 1f)] public float wobble = 0.3f;

    [Tooltip("How fast the ring glides into alignment when stopped")]
    public float alignSpeed = 4f;

    [Tooltip("Position in the wave: 0 = innermost. Leave at -1 to sort by ring size automatically")]
    public int order = -1;

    [Tooltip("Which ear this ring flies into (0 or 1). Leave at -1 to alternate automatically")]
    public int ear = -1;

    static readonly List<RingSpin> all = new List<RingSpin>();
    public static int Count => all.Count;

    float seed;
    Vector3 baseScale;
    Vector3 basePos;
    float size;         // used for automatic inner -> outer ordering
    float q = 1f;       // 1 = normal, 0 = inside its ear
    Renderer[] renderers;
    bool visible = true;

    void OnEnable()  { if (!all.Contains(this)) all.Add(this); }
    void OnDisable() { all.Remove(this); }

    void Awake()
    {
        baseScale = transform.localScale;
        basePos = transform.localPosition;
        renderers = GetComponentsInChildren<Renderer>();
        size = renderers.Length > 0 ? renderers[0].bounds.extents.magnitude : 0f;
    }

    void Start()
    {
        if (axis == Vector3.zero) axis = Random.onUnitSphere;
        axis.Normalize();
        seed = Random.value * 100f;

        if (randomize)
        {
            speed *= Random.Range(0.7f, 1.3f);
            if (Random.value < 0.5f) speed = -speed;
        }
    }

    public int WaveIndex()
    {
        if (order >= 0) return order;
        int idx = 0; // number of rings smaller than this one
        foreach (var r in all) if (r != this && r.size < size) idx++;
        return idx;
    }

    public int EarSide() => ear >= 0 ? ear : WaveIndex() % 2;

    // Where this ring goes when sucked in, in its parent's local space
    Vector3 EarTargetLocal()
    {
        var e = EarPop.ForSide(EarSide());
        if (e == null) return basePos; // no ears in the scene: just shrink in place
        Vector3 world = e.transform.position;
        return transform.parent != null ? transform.parent.InverseTransformPoint(world) : world;
    }

    // The ball's center in this ring's parent space (rings sit under 01_Core_Sphere, whose origin is the center)
    Vector3 BallCenterLocal() => transform.parent != null ? Vector3.zero : basePos;

    void Update()
    {
        float dt = Time.deltaTime;
        float sdt = dt * SpinController.SuckSpeed; // faster clock, only for flying into the ears
        var phase = SpinController.Current;
        int idx = WaveIndex();

        // --- In / out progress ---
        switch (phase)
        {
            case SpinController.Phase.EarsIn:
                break; // wait for the ears

            case SpinController.Phase.Shrinking:
                // Wait for my turn, then fly into my ear
                if (SpinController.ShrinkElapsed >= idx * SpinController.WaveDelay)
                    q = Mathf.Max(0f, q - sdt / SpinController.ShrinkTime);
                break;

            case SpinController.Phase.Ears:
                q = SpinController.InstantSuck ? 0f : Mathf.Max(0f, q - sdt / SpinController.ShrinkTime);
                break;

            case SpinController.Phase.Spreading:
                // Wait for my turn in the wave, then fly back out
                if (SpinController.SpreadElapsed >= idx * SpinController.WaveDelay)
                    q = Mathf.Min(1f, q + dt * SpinController.SpreadSpeed / SpinController.SpreadTime);
                break;

            default:
                q = Mathf.MoveTowards(q, 1f, dt / SpinController.TransitionTime);
                break;
        }

        // Size: shrinks while flying in; pops out with an overshoot pulse when spreading
        float s;
        bool goingIn = phase == SpinController.Phase.EarsIn ||
                       phase == SpinController.Phase.Shrinking ||
                       phase == SpinController.Phase.Ears;
        if (goingIn)
            s = q * q;
        else if (phase == SpinController.Phase.Spreading || phase == SpinController.Phase.Frozen)
            s = SpinController.EaseOutBack(q, SpinController.Overshoot);
        else
            s = Mathf.SmoothStep(0f, 1f, q);

        // Repeating wave while frozen; dies out smoothly as spinning ramps up after H
        float w = SpinController.PulseWeight;
        if (w > 0f) s *= 1f + SpinController.PulseAmount * SpinController.Pulse(idx) * w;

        transform.localScale = baseScale * s;
        SetVisible(s > 0.001f);

        // Position: flies INTO the ear on K, but grows back OUT of the ball's center on J / H
        if (q >= 1f) transform.localPosition = basePos;
        else
        {
            Vector3 from = goingIn ? EarTargetLocal() : BallCenterLocal();
            transform.localPosition = Vector3.Lerp(from, basePos, Mathf.SmoothStep(0f, 1f, q));
        }

        // --- Rotation ---
        // Flying into the ears: keep whatever angle the ring had when K was hit
        if (goingIn) return;

        if (SpinController.Paused)
        {
            // Glide into (and stay in) the shared aligned pose
            transform.localRotation = Quaternion.Slerp(
                transform.localRotation, SpinController.AlignedRotation,
                1f - Mathf.Exp(-dt * 5f / AlignTime(phase)));
            return;
        }

        // Perlin noise makes the speed drift gently instead of feeling mechanical
        float noise = (Mathf.PerlinNoise(seed, Time.time * 0.2f) - 0.5f) * 2f;
        float deg = speed * (1f + wobble * noise) * SpinController.Activity * dt;

        // Burst on H: an extra 330° whip, in this ring's own spin direction
        deg += Mathf.Sign(speed) * SpinController.BurstDelta;

        // Rotate in the parent's space, so the rings follow the eye when it moves
        transform.localRotation = Quaternion.AngleAxis(deg, axis) * transform.localRotation;
    }

    // Coming out of the ears (J) the rings straighten up at the slower J pace; otherwise fast
    static float AlignTime(SpinController.Phase phase) =>
        phase == SpinController.Phase.Spreading ? SpinController.JTransitionTime * 0.5f
                                                : SpinController.TransitionTime;

    public static IEnumerable<RingSpin> All => all;

    // 0 = ring is out, 1 = ring is fully inside its ear
    public float InAmount => 1f - q;

    void SetVisible(bool v)
    {
        if (v == visible) return;
        visible = v;
        foreach (var r in renderers) r.enabled = v;
    }
}