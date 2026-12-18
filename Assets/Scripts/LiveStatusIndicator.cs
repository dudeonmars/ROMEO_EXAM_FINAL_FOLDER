using UnityEngine;

/// <summary>
/// Attach to a sphere or another GameObject that has a Renderer.
/// Drag the GameObject with QuestLiveVoice into the Voice field.
/// Gray = offline, red = error, amber = connecting,
/// blue = microphone activity without audible output, green = audible voice output,
/// teal = connected and quiet.
/// This does not pretend to report the model's hidden reasoning state.
/// </summary>
[RequireComponent(typeof(Renderer))]
public class LiveStatusIndicator : MonoBehaviour
{
    public QuestLiveVoice voice;
    [Range(0.001f, 0.1f)] public float microphoneThreshold = 0.018f;
    [Min(0f)] public float listeningEnterSeconds = 0.08f;
    [Min(0f)] public float listeningExitSeconds = 0.2f;
    [Min(0f)] public float speakingEnterSeconds = 0.08f;
    [Min(0f)] public float speakingExitSeconds = 0.4f;
    public Color offlineColor = Color.gray;
    public Color errorColor = new Color(0.95f, 0.18f, 0.20f);
    public Color connectingColor = new Color(1f, 0.65f, 0.08f);
    public Color idleColor = new Color(0.05f, 0.8f, 0.73f);
    public Color listeningColor = new Color(0.12f, 0.45f, 1f);
    public Color speakingColor = new Color(0.12f, 0.95f, 0.38f);
    public bool pulseWhenSpeaking = true;

    private Renderer targetRenderer;
    private Material runtimeMaterial;
    private Vector3 originalScale;
    private string lastStatus;
    private bool listeningVisualActive;
    private bool speakingVisualActive;
    private float listeningTransitionTime;
    private float speakingTransitionTime;

    private void Awake()
    {
        targetRenderer = GetComponent<Renderer>();
        runtimeMaterial = targetRenderer.material; // Instance, not sharedMaterial.
        originalScale = transform.localScale;
        if (voice == null) voice = FindFirstObjectByType<QuestLiveVoice>();
    }

    private void Update()
    {
        UpdateSpeakingState();
        UpdateListeningState();

        string status;
        Color color;
        if (voice == null) { status = "No voice component"; color = offlineColor; }
        else if (voice.HasError) { status = "Error"; color = errorColor; }
        else if (!voice.IsConnected) { status = "Disconnected"; color = offlineColor; }
        else if (!voice.IsReady) { status = "Connecting"; color = connectingColor; }
        else if (speakingVisualActive) { status = "Speaking"; color = speakingColor; }
        else if (listeningVisualActive) { status = "Listening"; color = listeningColor; }
        else { status = "Ready"; color = idleColor; }

        runtimeMaterial.color = color;
        if (pulseWhenSpeaking && status == "Speaking")
            transform.localScale = originalScale * (1f + 0.07f * Mathf.Sin(Time.time * 9f));
        else transform.localScale = originalScale;

        if (status != lastStatus)
        {
            Debug.Log("[GPT-Live status] " + status);
            lastStatus = status;
        }
    }

    private void UpdateSpeakingState()
    {
        if (voice == null || !voice.IsConnected || !voice.IsReady)
        {
            speakingVisualActive = false;
            speakingTransitionTime = 0f;
            return;
        }

        bool rawSpeaking = voice.IsSpeaking;
        float requiredTime = rawSpeaking ? speakingEnterSeconds : speakingExitSeconds;
        if (speakingVisualActive == rawSpeaking)
        {
            speakingTransitionTime = 0f;
            return;
        }

        speakingTransitionTime += Time.deltaTime;
        if (speakingTransitionTime >= requiredTime)
        {
            speakingVisualActive = rawSpeaking;
            speakingTransitionTime = 0f;
        }
    }

    private void UpdateListeningState()
    {
        if (voice == null || !voice.IsConnected || !voice.IsReady || voice.IsSpeaking || speakingVisualActive)
        {
            listeningVisualActive = false;
            listeningTransitionTime = 0f;
            return;
        }

        float exitThreshold = microphoneThreshold * 0.65f;
        bool rawListening = listeningVisualActive
            ? voice.MicLevel >= exitThreshold
            : voice.MicLevel >= microphoneThreshold;
        float requiredTime = rawListening
            ? listeningEnterSeconds
            : listeningExitSeconds;
        if (listeningVisualActive == rawListening)
        {
            listeningTransitionTime = 0f;
            return;
        }

        listeningTransitionTime += Time.deltaTime;
        if (listeningTransitionTime >= requiredTime)
        {
            listeningVisualActive = rawListening;
            listeningTransitionTime = 0f;
        }
    }

    private void OnDestroy()
    {
        if (runtimeMaterial != null) Destroy(runtimeMaterial);
    }
}
