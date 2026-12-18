using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

// Put this on ONE object in the scene (e.g. Romeo).
//   K = stop + align, ears pop up, then the rings get sucked into the ears one by one
//   J = rings fly back out of the ears in a wave, ears disappear, rings keep pulsing, frozen
//   H = everything starts spinning again
public class SpinController : MonoBehaviour
{
    public enum Phase { Spinning, Aligning, EarsIn, Shrinking, Ears, Spreading, Frozen }

    [Tooltip("Allow the keyboard H/J/K test controls. Disable this when voice state drives the animation.")]
    public bool keyboardControls = true;

    public static Phase Current { get; private set; } = Phase.Spinning;
    public static bool Paused => Current != Phase.Spinning;

    // 1 = full spin speed, 0 = stopped. Eases so nothing snaps.
    public static float Activity { get; private set; } = 1f;

    public static Quaternion AlignedRotation { get; private set; } = Quaternion.identity;

    // Read by the rings, ears and ball
    public static float SuckSpeed { get; private set; } = 1f;
    public static float ShrinkTime { get; private set; }
    public static float ShrinkElapsed { get; private set; }
    public static float SpreadTime { get; private set; }
    public static float WaveDelay { get; private set; }
    public static float Overshoot { get; private set; }
    public static float SpreadElapsed { get; private set; }
    public static float EarsElapsed { get; private set; }
    public static float EarTime { get; private set; }
    public static float EarDelay { get; private set; }
    public static float EarOvershoot { get; private set; }
    public static float PulseTime { get; private set; }
    public static float PulseAmount { get; private set; }
    public static float PulseDuration { get; private set; }
    public static float PulsePeriod { get; private set; }

    public static bool EarsShown =>
        Current == Phase.EarsIn || Current == Phase.Shrinking || Current == Phase.Ears;

    [Tooltip("Speed of ONLY the part where the rings get sucked into the ears (1 = normal, 2 = twice as fast)")]
    [Range(0.25f, 10f)] public float suckSpeed = 4f;

    [Tooltip("Local rotation every ring settles into when aligned")]
    public Vector3 alignedRotation = Vector3.zero;

    [Tooltip("Seconds the rings get to align before the ears appear (0 = no waiting, ears + suck start instantly)")]
    public float alignTime = 0f;

    [Tooltip("Stop spinning instantly on K instead of easing down")]
    public bool instantStop = true;

    [Tooltip("Seconds for EVERY transition: suck into ears (K), fly back out (J), spin up (H). 0 = a single frame")]
    public float transitionTime = 0.1f;
    [Tooltip("Seconds for the J transition (ears -> rings fly back out). Slower than the others so the wave reads")]
    public float jTransitionTime = 1.13f;
    public static float JTransitionTime { get; private set; } = 1.13f;

    public static bool InstantSuck { get; private set; }
    public static float TransitionTime { get; private set; } = 0.1f;
    public static float SpreadSpeed { get; private set; } = 1f;

    [Header("Ears (K)")]
    [Tooltip("Seconds for each ear to pop up")]
    public float earTime = 0.2f;

    [Tooltip("Delay between the first and second ear")]
    public float earDelay = 0.05f;

    [Tooltip("Seconds after the ears start popping before the rings get sucked in (0 = at the exact same time)")]
    public float suckLead = 0f;

    [Tooltip("How bouncy the ears pop in (0 = none)")]
    [Range(0f, 4f)] public float earOvershoot = 2f;

    [Tooltip("Seconds for EACH ring to fly into its ear")]
    public float shrinkTime = 0.6f;

    [Header("Spread out (J)")]
    [Tooltip("Seconds for EACH ring to fly back out")]
    public float spreadTime = 0.8f;

    [Tooltip("Delay between rings in the wave (inner -> outer). Also used when they fly into the ears")]
    public float waveDelay = 0.11f;

    [Tooltip("How much each ring overshoots/pulses when spreading out (0 = none)")]
    [Range(0f, 4f)] public float spreadOvershoot = 2f;

    [Header("Idle wave (after J, until H)")]
    [Tooltip("How much each ring swells in the repeating wave (0.08 = +8%)")]
    [Range(0f, 0.5f)] public float pulseAmount = 0.08f;

    [Tooltip("How long one ring's swell lasts")]
    public float pulseDuration = 0.27f;

    [Tooltip("Seconds between waves")]
    public float pulsePeriod = 0.9f;

    [Header("Spin")]
    [Tooltip("How fast spinning slows down / speeds up")]
    public float easeSpeed = 3f;

    [Tooltip("Every time spinning starts (play, H), each ring whips around this many degrees...")]
    public float burstAngle = 330f;

    [Tooltip("...in this many seconds, then settles into the slow rotation")]
    public float burstDuration = 0.5f;

    // Extra degrees each ring turns THIS frame because of the burst (0 when no burst)
    public static float BurstDelta { get; private set; } = 0f;

    float timer;
    float burstElapsed;
    bool bursting;
    Phase lastPhase = Phase.Spinning;

    void Awake()
    {
        Current = Phase.Spinning;
        Activity = 1f;
        SpreadElapsed = 0f;
        ShrinkElapsed = 0f;
        EarsElapsed = 0f;
        PulseTime = 0f;
        bursting = true; burstElapsed = 0f; // burst on play too
        lastPhase = Phase.Spinning;
    }

    void Update()
    {
        AlignedRotation = Quaternion.Euler(alignedRotation);
        ShrinkTime = Mathf.Max(shrinkTime, 0.01f);
        SpreadTime = Mathf.Max(spreadTime, 0.01f);
        WaveDelay = waveDelay;
        Overshoot = spreadOvershoot;
        EarTime = Mathf.Max(earTime, 0.01f);
        EarDelay = earDelay;
        EarOvershoot = earOvershoot;
        PulseAmount = pulseAmount;
        PulseDuration = Mathf.Max(pulseDuration, 0.01f);
        PulsePeriod = Mathf.Max(pulsePeriod, 0.01f);

        float dt = Time.deltaTime;
        PulseTime += dt;
        int extra = Mathf.Max(0, RingSpin.Count - 1);
        float waveTotal = spreadTime + waveDelay * extra;
        float shrinkTotal = shrinkTime + waveDelay * extra;

        // --- Keys ---
        if (keyboardControls && Pressed(Key.K))
        {
            if (Current == Phase.Spinning)
            {
                if (instantStop) Activity = 0f; // rings freeze the moment K is hit
                EarsElapsed = 0f;
                if (transitionTime <= 0f)
                {
                    Current = Phase.Ears;        // rings are inside the ears on the very next frame
                    ShrinkElapsed = 999f;        // skip the gulps
                }
                else Current = Phase.EarsIn;     // animated suck, no aligning
            }
            else if (Current == Phase.Frozen || Current == Phase.Spreading) { Current = Phase.EarsIn; EarsElapsed = 0f; }
        }
        if (keyboardControls && Pressed(Key.J))
        {
            if (EarsShown)
            {
                Current = Phase.Spreading;
                SpreadElapsed = 0f;
            }
            else if (Current == Phase.Spinning)
            {
                // Straight from spinning: freeze, rings snap into alignment, idle wave starts
                if (instantStop) Activity = 0f;
                Current = Phase.Frozen;
                PulseTime = -waveDelay;
            }
        }
        if (keyboardControls && Pressed(Key.H))
        {
            if (Current == Phase.Frozen || Current == Phase.Aligning || Current == Phase.Ears)
                Current = Phase.Spinning;
        }

        // Every transition is squeezed into transitionTime seconds
        TransitionTime = Mathf.Max(transitionTime, 0.001f);
        InstantSuck = transitionTime <= 0f;
        SuckSpeed = shrinkTotal / TransitionTime;   // K: all rings into the ears
        JTransitionTime = Mathf.Max(jTransitionTime, 0.001f);
        SpreadSpeed = waveTotal / JTransitionTime; // J: all rings back out, wave included
        float sdt = dt * SuckSpeed;
        float pdt = dt * SpreadSpeed;

        // --- Phases ---
        switch (Current)
        {
            case Phase.Aligning:
                timer += dt;
                if (timer >= alignTime) { Current = Phase.EarsIn; EarsElapsed = 0f; }
                break;

            case Phase.EarsIn:
                EarsElapsed += dt;
                Current = Phase.Shrinking; ShrinkElapsed = 0f; // start sucking right away
                break;

            case Phase.Shrinking:
                EarsElapsed += dt;
                ShrinkElapsed += sdt;
                if (ShrinkElapsed >= shrinkTotal) Current = Phase.Ears;
                break;

            case Phase.Ears:
                EarsElapsed += dt;
                ShrinkElapsed += sdt; // lets the last "gulp" finish
                break;

            case Phase.Spreading:
                SpreadElapsed += pdt;
                if (SpreadElapsed >= waveTotal)
                {
                    Current = Phase.Frozen;
                    PulseTime = -waveDelay; // start the repeating wave (ball first)
                }
                break;
        }

        // H: spin back up within transitionTime
        Activity = Mathf.MoveTowards(Activity, Paused ? 0f : 1f, dt / TransitionTime);

        // Fast spin burst whenever spinning (re)starts, easing down into the slow rotation
        if (Current == Phase.Spinning && lastPhase != Phase.Spinning) { bursting = true; burstElapsed = 0f; }
        lastPhase = Current;

        // Exactly burstAngle degrees over burstDuration: fast start, eases into the slow spin
        BurstDelta = 0f;
        if (bursting && Current == Phase.Spinning)
        {
            float d = Mathf.Max(burstDuration, 0.001f);
            float prev = burstElapsed;
            burstElapsed = Mathf.Min(d, burstElapsed + dt);
            BurstDelta = burstAngle * (EaseOut(burstElapsed / d) - EaseOut(prev / d));
            if (burstElapsed >= d) bursting = false;
        }
        else bursting = false;
    }

    public void SetIdle()
    {
        if (Current == Phase.Spinning) return;
        Current = Phase.Spinning;
    }

    public void SetListening()
    {
        if (Current == Phase.EarsIn || Current == Phase.Shrinking || Current == Phase.Ears)
            return;

        Current = Phase.EarsIn;
        EarsElapsed = 0f;
        ShrinkElapsed = 0f;
    }

    public void SetSpeaking()
    {
        if (Current == Phase.Frozen) return;

        Current = Phase.Spreading;
        SpreadElapsed = 0f;
    }

    // Smooth bump (0 -> 1 -> 0) in the repeating wave.
    // index = position in the wave: -1 = ball, 0 = inner ring ... 3 = outer ring.
    public static float Pulse(float index)
    {
        if (PulsePeriod <= 0f || PulseDuration <= 0f) return 0f; // not set up yet (first frame)
        float t = PulseTime - index * WaveDelay;
        if (t < 0f) return 0f;
        t %= PulsePeriod;
        if (t > PulseDuration) return 0f;
        float x = Mathf.Sin(Mathf.PI * t / PulseDuration);
        return x * x;
    }

    // How strongly the idle wave applies: full while frozen, fades out after H.
    public static float PulseWeight =>
        Current == Phase.Frozen ? 1f :
        Current == Phase.Spinning ? 1f - Activity : 0f;

    // Speed curve: starts slow, shoots up to very fast (peak at 25% of the time),
    // then a long downhill back to slow. This is the progress (0..1) of that motion.
    static float EaseOut(float t) =>
        t * t * (10f + t * (-20f + t * (15f - 4f * t)));

    public static float EaseOutBack(float t, float s)
    {
        t -= 1f;
        return 1f + (s + 1f) * t * t * t + s * t * t;
    }

    enum Key { K, J, H }

    static bool Pressed(Key key)
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb == null) return false;
        switch (key)
        {
            case Key.K: return kb.kKey.wasPressedThisFrame;
            case Key.J: return kb.jKey.wasPressedThisFrame;
            default:    return kb.hKey.wasPressedThisFrame;
        }
#else
        switch (key)
        {
            case Key.K: return Input.GetKeyDown(KeyCode.K);
            case Key.J: return Input.GetKeyDown(KeyCode.J);
            default:    return Input.GetKeyDown(KeyCode.H);
        }
#endif
    }
}