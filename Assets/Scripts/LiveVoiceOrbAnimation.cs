using UnityEngine;

public class LiveVoiceOrbAnimation : MonoBehaviour
{
    private enum VoiceState
    {
        Idle,
        Listening,
        Speaking
    }

    public QuestLiveVoice voice;
    public SpinController animationController;
    [Range(0.001f, 0.1f)] public float listeningThreshold = 0.018f;
    [Min(0f)] public float listeningEnterSeconds = 0.08f;
    [Min(0f)] public float listeningExitSeconds = 0.2f;
    [Min(0f)] public float speakingEnterSeconds = 0.08f;
    [Min(0f)] public float speakingExitSeconds = 0.4f;

    private VoiceState currentState;
    private VoiceState candidateState;
    private float candidateDuration;

    private void Awake()
    {
        if (voice == null) voice = FindFirstObjectByType<QuestLiveVoice>();
        if (animationController == null) animationController = FindFirstObjectByType<SpinController>();
    }

    private void Start()
    {
        ApplyState(VoiceState.Idle);
    }

    private void Update()
    {
        if (voice == null || animationController == null) return;

        VoiceState nextState = DetermineState();
        if (nextState == currentState)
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
        if (candidateDuration >= TransitionDuration(nextState))
        {
            ApplyState(nextState);
            candidateDuration = 0f;
        }
    }

    private VoiceState DetermineState()
    {
        if (!voice.IsConnected || !voice.IsReady || voice.HasError)
            return VoiceState.Idle;

        if (voice.IsSpeaking)
            return VoiceState.Speaking;

        return voice.MicLevel >= listeningThreshold
            ? VoiceState.Listening
            : VoiceState.Idle;
    }

    private float TransitionDuration(VoiceState nextState)
    {
        if (nextState == VoiceState.Speaking) return speakingEnterSeconds;
        if (currentState == VoiceState.Speaking) return speakingExitSeconds;
        if (nextState == VoiceState.Listening) return listeningEnterSeconds;
        return listeningExitSeconds;
    }

    private void ApplyState(VoiceState state)
    {
        currentState = state;
        candidateState = state;

        switch (state)
        {
            case VoiceState.Listening:
                animationController.SetListening();
                break;
            case VoiceState.Speaking:
                animationController.SetSpeaking();
                break;
            default:
                animationController.SetIdle();
                break;
        }
    }
}
