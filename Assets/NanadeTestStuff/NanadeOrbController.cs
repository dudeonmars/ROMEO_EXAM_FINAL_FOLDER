using System.Collections.Generic;
using Oculus.Interaction;
using UnityEngine;

namespace NanadeTestStuff
{
    public enum NanadeOrbState
    {
        Idle,
        Listening,
        Thinking,
        Speaking
    }

    public sealed class NanadeOrbController : MonoBehaviour
    {
        [Header("State timing")]
        [Min(0.01f)] public float listeningDuration = 0.25f;
        [Min(0.01f)] public float speakingDuration = 0.25f;
        [Min(0.01f)] public float idleDuration = 0.25f;

        [Header("Idle motion")]
        [Range(0f, 1f)] public float idleActivity = 1f;
        [Min(0.01f)] public float idleSpinDuration = 1.3f;
        [Min(0f)] public float idleSpinMinTurns = 1.5f;
        [Min(0f)] public float idleSpinMaxTurns = 3.5f;

        [Header("Listening")]
        [Range(0f, 1f)] public float listeningScale = 0.035f;

        [Header("Thinking")]
        [Min(0f)] public float thinkingDuration = 5f;
        [Range(0f, 1f)] public float thinkingRingScale = 0f;
        [Min(0.1f)] public float thinkingBounceCyclesPerSecond = 1.5f;
        [Min(0.1f)] public float thinkingDropletCycle = 1.05f;
        [Range(0f, 1f)] public float thinkingDropletStretch = 0.18f;
        [Min(0f)] public float thinkingDropletImpact = 0.055f;

        [Header("Speaking ripple")]
        [Min(0.1f)] public float rippleDuration = 0.5f;
        [Tooltip("Optional extra delay after the word reaches its estimated headset playback time.")]
        [Min(0f)] public float wordStartPlaybackDelaySeconds = 0.35f;
        [Min(0f)] public float rippleRadialDistance = 0.3f;
        [Range(0f, 0.5f)] public float rippleScaleBoost = 0.05f;
        [Range(0f, 0.5f)] public float rippleCenterBoost = 0.04f;

        [Header("Voice adaptation")]
        public QuestLiveVoice voice;
        [Range(0.001f, 0.1f)] public float listeningThreshold = 0.018f;
        [Range(0.001f, 0.1f)] public float assistantSpeakingListeningThreshold = 0.035f;
        [Min(0f)] public float assistantSpeakingListeningHoldSeconds = 0.12f;
        [Min(0f)] public float silenceBeforeThinkingSeconds = 0.5f;
        [Min(0f)] public float listeningEnterSeconds = 0f;
        [Min(0f)] public float listeningExitSeconds = 0.05f;
        [Min(0f)] public float speakingEnterSeconds = 0.08f;
        [Min(0f)] public float speakingExitSeconds = 0.4f;
        [Min(0f)] public float thinkingEnterSeconds = 0.18f;
        [Min(0f)] public float thinkingExitSeconds = 0.25f;

        public NanadeOrbState State { get; private set; } = NanadeOrbState.Idle;
        public float StateProgress { get; private set; }
        public float ListeningProgress { get; private set; } = 1f;
        public float SpeakingProgress { get; private set; }
        public float SpeakingLevel { get; private set; }
        public float SpeakingEnergy { get; private set; }
        public float IdleActivity { get; private set; } = 1f;
        public float ListeningWave { get; private set; }
        public float TransitionScale { get; private set; } = 1f;
        public float ThinkingProgress { get; private set; }
        public float ThinkingTime { get; private set; }
        public float IdleBurstProgress { get; private set; } = 1f;
        public int IdleBurstId { get; private set; }
        public bool IsIdleBurstActive =>
            State == NanadeOrbState.Idle && IdleBurstProgress < 1f;

        private readonly HashSet<NanadeOrbRing> rings = new();
        private NanadeOrbState visualState = NanadeOrbState.Idle;
        private NanadeOrbState candidateState = NanadeOrbState.Idle;
        private float candidateDuration;
        private float quietDuration;
        private float assistantOverlapSpeechDuration;
        private float assistantOverlapSilenceDuration;
        private bool participantInterruptingAssistant;
        private float elapsed;
        private bool speakingHalosCreated;
        private bool visualStateOverrideActive;
        private NanadeOrbState visualStateOverride;
        private Grabbable grabbable;
        private Camera facingCamera;
        private readonly List<float> activeRipples = new();
        private readonly Queue<float> pendingWordRippleTimes = new();

        public IReadOnlyCollection<NanadeOrbRing> Rings => rings;

        private void LateUpdate()
        {
            if (grabbable != null && grabbable.SelectingPointsCount > 0)
            {
                return;
            }

            if (facingCamera == null)
            {
                facingCamera = Camera.main;
            }
            if (facingCamera == null)
            {
                return;
            }

            Vector3 directionToUser = facingCamera.transform.position - transform.position;
            directionToUser = Vector3.ProjectOnPlane(directionToUser, Vector3.up);
            if (directionToUser.sqrMagnitude < 0.0001f)
            {
                return;
            }

            Quaternion targetRotation = Quaternion.LookRotation(directionToUser, Vector3.up);
            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                1f - Mathf.Exp(-Time.deltaTime * 8f));
        }

        private void Start()
        {
            CreateSpeakingHalos();
            grabbable = GetComponent<Grabbable>();
            if (voice == null)
            {
                voice = FindFirstObjectByType<QuestLiveVoice>();
            }
            if (voice != null)
            {
                voice.WordStarted -= OnWordStarted;
                voice.WordStarted += OnWordStarted;
            }
            ApplyVoiceState(NanadeOrbState.Idle);
        }

        private void OnDestroy()
        {
            if (voice != null)
            {
                voice.WordStarted -= OnWordStarted;
            }
        }

        private void Update()
        {
            if (visualStateOverrideActive)
            {
                SetSpeakingLevel(voice != null && voice.IsSpeaking ? voice.OutputLevel : 0f);
                if (State != visualStateOverride)
                {
                    ApplyVoiceState(visualStateOverride);
                }
            }
            else
            {
                UpdateFromVoice();
            }

            DispatchScheduledWordRipples();
            elapsed += Time.deltaTime;

            if (State == NanadeOrbState.Idle)
            {
                IdleBurstProgress = Mathf.MoveTowards(
                    IdleBurstProgress,
                    1f,
                    Time.deltaTime / Mathf.Max(idleSpinDuration, 0.01f));
            }

            float duration = State switch
            {
                NanadeOrbState.Listening => listeningDuration,
                NanadeOrbState.Thinking => thinkingDuration,
                NanadeOrbState.Speaking => speakingDuration,
                _ => idleDuration
            };
            StateProgress = duration <= 0f
                ? 1f
                : Mathf.Clamp01(elapsed / duration);

            if (State == NanadeOrbState.Listening)
            {
                ListeningProgress = Mathf.SmoothStep(1f, 0f, StateProgress);
                IdleActivity = Mathf.MoveTowards(
                    IdleActivity, 0f, Time.deltaTime / idleDuration);
            }
            else if (State == NanadeOrbState.Speaking)
            {
                for (int i = activeRipples.Count - 1; i >= 0; i--)
                {
                    activeRipples[i] += Time.deltaTime;
                    if (activeRipples[i] >= rippleDuration + 0.16f)
                    {
                        activeRipples.RemoveAt(i);
                    }
                }
                ListeningProgress = Mathf.MoveTowards(
                    ListeningProgress, 1f, Time.deltaTime / speakingDuration);
                IdleActivity = Mathf.MoveTowards(
                    IdleActivity, 0f, Time.deltaTime / idleDuration);
                SpeakingProgress = Mathf.Lerp(
                    SpeakingProgress, 1f,
                    1f - Mathf.Exp(-Time.deltaTime * 8f));
            }
            else if (State == NanadeOrbState.Thinking)
            {
                ThinkingTime += Time.deltaTime;
                ListeningProgress = Mathf.MoveTowards(
                    ListeningProgress, 1f, Time.deltaTime / idleDuration);
                IdleActivity = Mathf.MoveTowards(
                    IdleActivity, 0f, Time.deltaTime / idleDuration);
                ThinkingProgress = Mathf.Lerp(
                    ThinkingProgress, 1f,
                    1f - Mathf.Exp(-Time.deltaTime * 9f));
                SpeakingProgress = Mathf.MoveTowards(
                    SpeakingProgress, 0f, Time.deltaTime / idleDuration);
            }
            else
            {
                activeRipples.Clear();
                SpeakingLevel = Mathf.MoveTowards(
                    SpeakingLevel, 0f, Time.deltaTime * 2f);
                SpeakingEnergy = Mathf.MoveTowards(
                    SpeakingEnergy, 0f, Time.deltaTime * 2f);
                ThinkingProgress = Mathf.MoveTowards(
                    ThinkingProgress, 0f, Time.deltaTime / idleDuration);
                ListeningProgress = Mathf.MoveTowards(
                    ListeningProgress, 1f, Time.deltaTime / idleDuration);
                IdleActivity = Mathf.MoveTowards(
                    IdleActivity, idleActivity, Time.deltaTime / idleDuration);
                SpeakingProgress = Mathf.MoveTowards(
                    SpeakingProgress, 0f, Time.deltaTime / idleDuration);
            }

            if (!visualStateOverrideActive
                && State == NanadeOrbState.Thinking
                && thinkingDuration > 0f
                && ThinkingTime >= thinkingDuration)
            {
                ApplyVoiceState(NanadeOrbState.Idle);
            }

            ListeningWave = ListeningProgress;
            TransitionScale = 1f - 0.08f * (1f - IdleActivity);
        }

        private void UpdateFromVoice()
        {
            if (voice == null)
            {
                ApplyVoiceStateDebounced(NanadeOrbState.Idle);
                SetSpeakingLevel(0f);
                return;
            }

            SetSpeakingLevel(voice.IsSpeaking ? voice.OutputLevel : 0f);

            if (voice.MicLevel >= listeningThreshold)
            {
                quietDuration = 0f;
            }
            else
            {
                quietDuration += Time.deltaTime;
            }

            UpdateAssistantOverlap();
            ApplyVoiceStateDebounced(DetermineVoiceState());
        }

        private void UpdateAssistantOverlap()
        {
            if (!voice.IsSpeaking)
            {
                assistantOverlapSpeechDuration = 0f;
                assistantOverlapSilenceDuration = 0f;
                participantInterruptingAssistant = false;
                return;
            }

            if (voice.MicLevel >= assistantSpeakingListeningThreshold)
            {
                assistantOverlapSpeechDuration += Time.deltaTime;
                assistantOverlapSilenceDuration = 0f;
                if (assistantOverlapSpeechDuration >= assistantSpeakingListeningHoldSeconds)
                {
                    participantInterruptingAssistant = true;
                }
                return;
            }

            assistantOverlapSpeechDuration = 0f;
            if (!participantInterruptingAssistant)
            {
                return;
            }

            assistantOverlapSilenceDuration += Time.deltaTime;
            if (assistantOverlapSilenceDuration >= 0.3f)
            {
                participantInterruptingAssistant = false;
                assistantOverlapSilenceDuration = 0f;
            }
        }

        private NanadeOrbState DetermineVoiceState()
        {
            if (!voice.IsConnected || !voice.IsReady || voice.HasError)
            {
                return NanadeOrbState.Idle;
            }
            if (voice.IsSpeaking && !participantInterruptingAssistant)
            {
                return NanadeOrbState.Speaking;
            }
            if (participantInterruptingAssistant
                || voice.MicLevel >= listeningThreshold ||
                (visualState == NanadeOrbState.Listening &&
                 quietDuration < silenceBeforeThinkingSeconds))
            {
                return NanadeOrbState.Listening;
            }
            if (visualState == NanadeOrbState.Listening ||
                visualState == NanadeOrbState.Thinking)
            {
                return NanadeOrbState.Thinking;
            }
            return NanadeOrbState.Idle;
        }

        private void ApplyVoiceStateDebounced(NanadeOrbState nextState)
        {
            if (nextState == NanadeOrbState.Speaking
                && nextState != visualState)
            {
                ApplyVoiceState(nextState);
                return;
            }

            if (nextState == visualState)
            {
                candidateState = nextState;
                candidateDuration = 0f;
                return;
            }
            if (candidateState != nextState)
            {
                candidateState = nextState;
                candidateDuration = 0f;
            }
            candidateDuration += Time.deltaTime;
            if (candidateDuration >= VoiceTransitionDuration(nextState))
            {
                ApplyVoiceState(nextState);
            }
        }

        private float VoiceTransitionDuration(NanadeOrbState nextState)
        {
            if (nextState == NanadeOrbState.Speaking) return speakingEnterSeconds;
            if (nextState == NanadeOrbState.Listening && visualState == NanadeOrbState.Speaking)
                return listeningEnterSeconds;
            if (nextState == NanadeOrbState.Thinking)
            {
                return visualState == NanadeOrbState.Idle
                    ? thinkingEnterSeconds
                    : thinkingExitSeconds;
            }
            if (visualState == NanadeOrbState.Speaking) return speakingExitSeconds;
            if (visualState == NanadeOrbState.Thinking) return thinkingExitSeconds;
            if (nextState == NanadeOrbState.Listening) return listeningEnterSeconds;
            return listeningExitSeconds;
        }

        private void ApplyVoiceState(NanadeOrbState state)
        {
            visualState = state;
            candidateState = state;
            candidateDuration = 0f;

            switch (state)
            {
                case NanadeOrbState.Listening:
                    SetListening();
                    break;
                case NanadeOrbState.Thinking:
                    SetThinking();
                    break;
                case NanadeOrbState.Speaking:
                    SetSpeaking();
                    break;
                default:
                    SetIdle();
                    break;
            }
        }

        public void RegisterRing(NanadeOrbRing ring)
        {
            rings.Add(ring);
        }

        public void UnregisterRing(NanadeOrbRing ring)
        {
            rings.Remove(ring);
        }

        public void SetIdle()
        {
            if (State == NanadeOrbState.Idle)
            {
                StartIdleBurst();
                return;
            }
            RequestState(NanadeOrbState.Idle);
        }

        private void StartIdleBurst()
        {
            IdleBurstProgress = 0f;
            IdleBurstId++;
        }

        public void SetListening() => RequestState(NanadeOrbState.Listening);
        public void SetThinking() => RequestState(NanadeOrbState.Thinking);
        public void SetSpeaking() => RequestState(NanadeOrbState.Speaking);

        public void SetVisualStateOverride(NanadeOrbState state)
        {
            visualStateOverrideActive = true;
            visualStateOverride = state;
            ApplyVoiceState(state);
        }

        public void ClearVisualStateOverride()
        {
            visualStateOverrideActive = false;
        }

        public void SetSpeakingLevel(float level)
        {
            float target = Mathf.Clamp01(level);
            SpeakingLevel = Mathf.Lerp(
                SpeakingLevel,
                target,
                1f - Mathf.Exp(-Time.deltaTime * (target > SpeakingLevel ? 8f : 3f)));
            SpeakingEnergy = Mathf.Lerp(
                SpeakingEnergy,
                target * target,
                1f - Mathf.Exp(-Time.deltaTime * 4f));
        }

        private void StartRipple()
        {
            activeRipples.Add(0f);
            while (activeRipples.Count > 16)
            {
                activeRipples.RemoveAt(0);
            }
        }

        private void OnWordStarted(string word)
        {
            if (visualStateOverrideActive
                && visualStateOverride != NanadeOrbState.Speaking)
            {
                return;
            }

            pendingWordRippleTimes.Enqueue(
                Time.time + Mathf.Max(0f, wordStartPlaybackDelaySeconds));
        }

        private void DispatchScheduledWordRipples()
        {
            if (State != NanadeOrbState.Speaking)
            {
                return;
            }

            while (pendingWordRippleTimes.Count > 0
                && pendingWordRippleTimes.Peek() <= Time.time)
            {
                pendingWordRippleTimes.Dequeue();
                StartRipple();
            }
        }

        public float GetSpeakingRipple()
        {
            float combined = 0f;
            foreach (float age in activeRipples)
            {
                if (age <= 0f || age >= rippleDuration)
                {
                    continue;
                }

                float phase = age / rippleDuration;
                float attack = Mathf.Sin(phase * Mathf.PI);
                combined += attack * attack
                    * Mathf.Exp(-phase * 1.15f);
            }
            return Mathf.Min(combined, 1f);
        }

        private void RequestState(NanadeOrbState nextState)
        {
            if (State == nextState)
            {
                return;
            }

            State = nextState;
            elapsed = 0f;
            StateProgress = 0f;

            if (nextState == NanadeOrbState.Listening)
            {
                ListeningProgress = 1f;
            }
            if (nextState == NanadeOrbState.Thinking)
            {
                ThinkingProgress = 1f;
                ThinkingTime = 0f;
            }
            if (nextState == NanadeOrbState.Idle)
            {
                StartIdleBurst();
                SpeakingLevel = 0f;
                SpeakingEnergy = 0f;
            }
            if (nextState != NanadeOrbState.Thinking)
            {
                ThinkingTime = 0f;
            }
        }

        private void CreateSpeakingHalos()
        {
            if (speakingHalosCreated)
            {
                return;
            }
            speakingHalosCreated = true;

            NanadeOrbRing[] templates =
                GetComponentsInChildren<NanadeOrbRing>(true);
            if (templates.Length == 0)
            {
                return;
            }

            for (int i = 0; i < 5; i++)
            {
                NanadeOrbRing template = templates[i % templates.Length];
                GameObject halo = Instantiate(template.gameObject, transform);
                halo.name = "Speaking Halo Ring " + (i + 1);

                NanadeOrbRing originalRing = halo.GetComponent<NanadeOrbRing>();
                Destroy(originalRing);

                NanadeOrbRing haloRing = halo.AddComponent<NanadeOrbRing>();
                haloRing.speakingHalo = true;
                haloRing.speakingHaloScale = 0.50f + i * 0.075f;
                haloRing.ringIndex = i;
                haloRing.rotationAxis = template.rotationAxis;
                haloRing.direction = template.direction;
                haloRing.idleScale = 1f;

                halo.transform.localPosition = Vector3.zero;
                halo.transform.localRotation = Quaternion.identity;
                halo.transform.localScale =
                    Vector3.one * haloRing.speakingHaloScale;
            }
        }
    }
}
