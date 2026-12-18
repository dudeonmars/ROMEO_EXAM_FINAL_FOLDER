using System;
using System.Collections;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Text;
using System.Threading.Tasks;
using NativeWebSocket;
using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public class QuestLiveVoice : MonoBehaviour
{
    private static readonly Stopwatch MonotonicClock = Stopwatch.StartNew();

    [Tooltip("Quest URL. For USB testing, use localhost with ADB reverse; for Wi-Fi, use the Mac's LAN IP.")]
    public string relayUrl = "ws://127.0.0.1:8080";
    [Tooltip("Used in the Unity Editor and Meta XR Simulator on the same computer.")]
    public string editorRelayUrl = "ws://127.0.0.1:8080";
    public int microphoneFrequency = 48000;
    public int outputFrequency = 24000;
    public int outputBufferSeconds = 12;
    [Range(20, 200)] public int inputPacketMilliseconds = 100;
    [Range(0f, 0.1f)] public float outputAudioThreshold = 0.0001f;
    [Min(50f)] public float outputActivityTimeoutMilliseconds = 350f;
    [Tooltip("Fine-tune the DSP-buffer latency estimate for the headset output device.")]
    [Range(-0.2f, 0.2f)] public float outputLatencyAdjustmentSeconds;
    public bool diagnosticsEnabled;
    [Min(0.25f)] public float diagnosticsLogIntervalSeconds = 1f;
    [Tooltip("Delay before retrying the relay while the headset is worn.")]
    [Min(0.5f)] public float reconnectIntervalSeconds = 2f;

    private WebSocket socket;
    private Coroutine relayConnectionLoop;
    private AudioClip microphoneClip;
    private string microphoneDevice;
    private int previousMicPosition;
    private readonly Queue<float> playback = new Queue<float>();
    private readonly Queue<PendingWordStart> pendingWordStarts = new Queue<PendingWordStart>();
    private readonly Queue<ScheduledWordStart> readyWordStarts = new Queue<ScheduledWordStart>();
    private readonly object playbackLock = new object();
    private AudioSource speaker;
    private bool sessionStarted;
    private float inputPhase;
    private readonly List<float> inputPending = new List<float>();
    private int actualMicRate;
    private readonly Queue<PendingPacket> pendingSends = new Queue<PendingPacket>();
    private readonly object sendLock = new object();
    private bool sendPumpRunning;
    private const int MaxPendingPackets = 8;
    private double nextDiagnosticsLogTime;
    private double lastPacketPreparedTime;
    private double lastSendCompletedTime;
    private double lastSendQueueDelayMilliseconds;
    private double lastIncomingAudioTime;
    private int lastIncomingAudioSamples;
    private bool playbackStartedPending;
    private double lastPlaybackStartedTime;
    private double lastPlaybackSampleConsumedTime;
    private bool previousAudioAudible;
    private double lastOutputOnsetTime;
    private long outputSamplesReceived;
    private long outputSamplesConsumed;
    private double outputPlaybackLatencySeconds;

    // Public state for scene visuals and debugging.
    public bool IsConnected => socket != null && socket.State == WebSocketState.Open;
    public bool IsReady => sessionStarted;
    public bool IsSpeaking
    {
        get
        {
            lock (playbackLock)
            {
                double now = MonotonicSeconds();
                return lastPlaybackSampleConsumedTime > 0 &&
                    now >= lastPlaybackStartedTime &&
                    now <= lastPlaybackSampleConsumedTime
                        + outputActivityTimeoutMilliseconds / 1000.0;
            }
        }
    }
    public float MicLevel { get; private set; }
    public float OutputLevel { get; private set; }
    public float OutputPeak { get; private set; }
    public float OutputOnset { get; private set; }
    public bool HasError { get; private set; }
    public bool MicrophoneAvailable => microphoneClip != null && !string.IsNullOrEmpty(microphoneDevice);
    public event Action<string> WordStarted;


    private void Start()
    {
        speaker = GetComponent<AudioSource>();
        speaker.spatialBlend = 1f;
        speaker.loop = true;
        AudioSettings.GetDSPBufferSize(out int dspBufferLength, out int dspBufferCount);
        int dspSampleRate = AudioSettings.outputSampleRate;
        double dspBufferLatency = dspSampleRate > 0
            ? (double)dspBufferLength * dspBufferCount / dspSampleRate
            : 0d;
        outputPlaybackLatencySeconds = Math.Max(
            0d, dspBufferLatency + outputLatencyAdjustmentSeconds);
        Debug.LogFormat(
            "[GPT-Live] Estimated headset output latency: {0:0} ms.",
            outputPlaybackLatencySeconds * 1000d);
        var outputClip = AudioClip.Create("Live voice", outputFrequency * outputBufferSeconds, 1,
            outputFrequency, true, OnAudioRead);
        speaker.clip = outputClip;
        speaker.Play();

        nextDiagnosticsLogTime = MonotonicSeconds() + diagnosticsLogIntervalSeconds;
        OVRManager.HMDMounted += OnHeadsetMounted;
        OVRManager.HMDUnmounted += OnHeadsetUnmounted;
        if (IsHeadsetWorn()) StartSession();
    }

    private void OnHeadsetMounted() => StartSession();

    private void OnHeadsetUnmounted()
    {
        if (!IsHeadsetWorn()) StopSession();
    }

    // The Editor and Meta XR Simulator have no real presence signal, so they always count as worn.
    private static bool IsHeadsetWorn()
    {
#if UNITY_EDITOR
        return true;
#else
        return OVRPlugin.userPresent;
#endif
    }

    private void StartSession()
    {
        if (relayConnectionLoop != null || !StartMicrophone()) return;
        relayConnectionLoop = StartCoroutine(RelayConnectionLoop());
    }

    private void StopSession()
    {
        if (relayConnectionLoop != null)
        {
            StopCoroutine(relayConnectionLoop);
            relayConnectionLoop = null;
        }
        StopMicrophone();
        ClearPlaybackBuffer();
        ResetSendState();
        sessionStarted = false;
        HasError = false;
        WebSocket closing = socket;
        socket = null;
        if (closing != null) _ = CloseSocketAsync(closing);
    }

    private IEnumerator RelayConnectionLoop()
    {
        while (true)
        {
            string connectionUrl = relayUrl;
#if UNITY_EDITOR
            connectionUrl = editorRelayUrl;
#endif
            // NativeWebSocket cannot reopen a socket, so each attempt gets a new instance.
            var attempt = new WebSocket(connectionUrl);
            attempt.OnOpen += () => { HasError = false; Debug.Log("Relay connected"); };
            attempt.OnError += e => { HasError = true; Debug.LogError("Relay: " + e); };
            attempt.OnClose += e => { sessionStarted = false; Debug.Log("Relay closed: " + e); };
            attempt.OnMessage += bytes => HandleEvent(Encoding.UTF8.GetString(bytes));
            socket = attempt;
            _ = attempt.Connect();
            yield return new WaitWhile(() => attempt.State == WebSocketState.Connecting || attempt.State == WebSocketState.Open);
            attempt.CancelConnection();
#if !UNITY_WEBGL || UNITY_EDITOR
            attempt.DispatchMessageQueue();
#endif
            sessionStarted = false;
            yield return new WaitForSeconds(reconnectIntervalSeconds);
        }
    }

    private static async Task CloseSocketAsync(WebSocket closing)
    {
        if (closing.State != WebSocketState.Open)
        {
            closing.CancelConnection();
            return;
        }

        try { await closing.Close(); }
        catch (Exception e) { Debug.LogWarning("Relay close failed: " + e.Message); }
    }

    private bool StartMicrophone()
    {
        if (Microphone.devices.Length == 0)
        {
#if UNITY_EDITOR
            Debug.LogWarning("No microphone available in the Unity Editor; continuing so XR Simulator connectivity can be tested.");
            return true;
#else
            HasError = true;
            Debug.LogError("No microphone available");
            return false;
#endif
        }

        microphoneDevice = Microphone.devices[0];
        microphoneClip = Microphone.Start(microphoneDevice, true, 10, microphoneFrequency);
        if (microphoneClip == null)
        {
#if UNITY_EDITOR
            Debug.LogWarning("Unity could not start a microphone in the Editor; continuing so XR Simulator connectivity can be tested.");
            return true;
#else
            HasError = true;
            Debug.LogError("Unity could not start the microphone");
            return false;
#endif
        }

        actualMicRate = microphoneClip.frequency;
        Debug.Log("Microphone frequency: " + actualMicRate);
        return true;
    }

    private void StopMicrophone()
    {
        if (microphoneClip != null) Microphone.End(microphoneDevice);
        microphoneClip = null;
        MicLevel = 0f;
    }

    // Skip audio captured before the session was ready so stale speech is not sent.
    private void DiscardMicrophoneBacklog()
    {
        if (microphoneClip == null) return;
        previousMicPosition = Mathf.Max(0, Microphone.GetPosition(microphoneDevice));
        inputPending.Clear();
        inputPhase = 0f;
    }

    private void ResetSendState()
    {
        lock (sendLock)
        {
            pendingSends.Clear();
            sendPumpRunning = false;
        }
    }

    private void HandleEvent(string json)
    {
        LiveEvent evt;
        try { evt = JsonUtility.FromJson<LiveEvent>(json); } catch { return; }
        if (evt == null) return;
        if (evt.type == "session.started") { DiscardMicrophoneBacklog(); sessionStarted = true; Debug.Log("GPT-Live ready"); }
        if (evt.type == "error" || evt.type == "relay.error") { HasError = true; Debug.LogError("Live event: " + json); }
        if (evt.type == "session.word.started")
        {
            lock (playbackLock)
            {
                long samplePosition = outputSamplesReceived;
                if (samplePosition < outputSamplesConsumed)
                {
                    readyWordStarts.Enqueue(new ScheduledWordStart(
                        evt.word, MonotonicSeconds() + outputPlaybackLatencySeconds));
                }
                else
                {
                    pendingWordStarts.Enqueue(
                        new PendingWordStart(samplePosition, evt.word));
                }
            }
        }
        if (evt.type == "session.output_audio.delta" && !string.IsNullOrEmpty(evt.delta))
        {
            byte[] pcm;
            try { pcm = Convert.FromBase64String(evt.delta); } catch { return; }
            lastIncomingAudioTime = MonotonicSeconds();
            lastIncomingAudioSamples = pcm.Length / 2;
            lock (playbackLock)
            {
                for (int i = 0; i + 1 < pcm.Length; i += 2)
                {
                    short sample = (short)(pcm[i] | (pcm[i + 1] << 8));
                    playback.Enqueue(sample / 32768f);
                }
                outputSamplesReceived += pcm.Length / 2;
                bool droppedSamples = false;
                while (playback.Count > outputFrequency * outputBufferSeconds)
                {
                    playback.Dequeue();
                    outputSamplesConsumed++;
                    droppedSamples = true;
                }
                if (droppedSamples)
                {
                    DiscardWordStartsBeforePlaybackCursor();
                }
            }
        }
        // Drop unplayed speech on an interruption; event naming follows current GPT-Live docs.
        if (evt.type == "session.output_audio.cleared")
        {
            ClearPlaybackBuffer();
        }
    }

    private void ClearPlaybackBuffer()
    {
        lock (playbackLock)
        {
            playback.Clear();
            pendingWordStarts.Clear();
            readyWordStarts.Clear();
            outputSamplesReceived = 0;
            outputSamplesConsumed = 0;
            lastPlaybackStartedTime = 0d;
            lastPlaybackSampleConsumedTime = 0d;
            lastOutputOnsetTime = 0d;
            previousAudioAudible = false;
            playbackStartedPending = false;
            OutputLevel = 0f;
            OutputPeak = 0f;
            OutputOnset = 0f;
        }
    }

    private void Update()
    {
#if !UNITY_WEBGL || UNITY_EDITOR
        socket?.DispatchMessageQueue();
#endif
        DispatchWordStartEvents();
        EmitDiagnosticsIfDue();
        if (!sessionStarted || microphoneClip == null || !Microphone.IsRecording(microphoneDevice)) return;
        int position = Microphone.GetPosition(microphoneDevice);
        if (position < 0 || position == previousMicPosition) return;
        int count = position - previousMicPosition;
        if (count < 0) count += microphoneClip.samples;
        if (count <= 0 || count > microphoneClip.samples) return;
        float[] samples = new float[count];
        microphoneClip.GetData(samples, previousMicPosition);
        previousMicPosition = position;
        float sumSquares = 0f;
        for (int i = 0; i < samples.Length; i++) sumSquares += samples[i] * samples[i];
        MicLevel = Mathf.Sqrt(sumSquares / samples.Length);
        // Basic mono downsampling from the actual microphone sample rate to 24 kHz.
        float step = actualMicRate / 24000f;
        if (step < 1f) { HasError = true; Debug.LogError("Microphone must support >= 24000 Hz"); sessionStarted = false; return; }
        while (inputPhase < samples.Length)
        {
            inputPending.Add(samples[Mathf.Min((int)inputPhase, samples.Length - 1)]);
            inputPhase += step;
        }
        inputPhase -= samples.Length;
        // Send packets in FIFO order. Keep silence streaming for automatic turn detection.
        int packetSamples = Mathf.Max(1, 24000 * inputPacketMilliseconds / 1000);
        while (inputPending.Count >= packetSamples && socket != null && socket.State == WebSocketState.Open)
        {
            lock (sendLock)
            {
                if (pendingSends.Count >= MaxPendingPackets)
                {
                    HasError = true;
                    sessionStarted = false;
                    Debug.LogError("Relay send queue is full; stopping capture to preserve audio order.");
                    return;
                }
            }

            byte[] pcm = new byte[packetSamples * 2];
            for (int i = 0; i < packetSamples; i++)
            {
                short v = (short)(Mathf.Clamp(inputPending[i], -1f, 1f) * 32767f);
                pcm[i * 2] = (byte)v;
                pcm[i * 2 + 1] = (byte)(v >> 8);
            }
            string json = "{\"type\":\"session.input_audio.append\",\"audio\":\"" + Convert.ToBase64String(pcm) + "\"}";
            if (!EnqueuePacket(json, MonotonicSeconds())) return;
            inputPending.RemoveRange(0, packetSamples);
        }
    }

    private void OnAudioRead(float[] data)
    {
        double callbackStartTime = MonotonicSeconds();
        lock (playbackLock)
        {
            bool audibleOutput = false;
            int firstAudibleSampleIndex = -1;
            int lastAudibleSampleIndex = -1;
            float sumSquares = 0f;
            float peak = 0f;
            for (int i = 0; i < data.Length; i++)
            {
                if (playback.Count > 0)
                {
                    while (pendingWordStarts.Count > 0
                        && pendingWordStarts.Peek().samplePosition <= outputSamplesConsumed)
                    {
                        PendingWordStart wordStart = pendingWordStarts.Dequeue();
                        double playbackTime = callbackStartTime
                            + i / (double)outputFrequency
                            + outputPlaybackLatencySeconds;
                        readyWordStarts.Enqueue(new ScheduledWordStart(
                            wordStart.word, playbackTime));
                    }
                    data[i] = playback.Dequeue();
                    outputSamplesConsumed++;
                    float magnitude = Mathf.Abs(data[i]);
                    if (magnitude > outputAudioThreshold)
                    {
                        audibleOutput = true;
                        if (firstAudibleSampleIndex < 0)
                            firstAudibleSampleIndex = i;
                        lastAudibleSampleIndex = i;
                    }
                    sumSquares += data[i] * data[i];
                    peak = Mathf.Max(peak, magnitude);
                }
                else data[i] = 0f;
            }
            float rms = data.Length > 0
                ? Mathf.Sqrt(sumSquares / data.Length)
                : 0f;
            float cleanRms = Mathf.Clamp01(rms * 7f);
            float cleanPeak = Mathf.Clamp01(peak * 1.35f);
            float targetLevel = Mathf.Clamp01(cleanRms * 0.72f + cleanPeak * 0.28f);
            double now = MonotonicSeconds();
            bool onset = audibleOutput
                && (!previousAudioAudible
                    || (now - lastOutputOnsetTime >= 0.06
                        && (targetLevel - OutputLevel > 0.09
                            || peak - OutputPeak > 0.12)));
            if (onset)
            {
                lastOutputOnsetTime = now;
            }
            OutputLevel = Mathf.Lerp(
                OutputLevel,
                targetLevel,
                audibleOutput ? 0.18f : 0.065f);
            OutputPeak = Mathf.Lerp(OutputPeak, cleanPeak, audibleOutput ? 0.18f : 0.055f);
            OutputOnset = Mathf.Lerp(
                OutputOnset,
                onset ? 1f : 0f,
                onset ? 0.75f : 0.12f);
            bool playbackStarted = audibleOutput && !previousAudioAudible;
            previousAudioAudible = audibleOutput;
            if (audibleOutput)
            {
                if (playbackStarted)
                {
                    lastPlaybackStartedTime = callbackStartTime
                        + firstAudibleSampleIndex / (double)outputFrequency
                        + outputPlaybackLatencySeconds;
                    playbackStartedPending = true;
                }
                lastPlaybackSampleConsumedTime = callbackStartTime
                    + lastAudibleSampleIndex / (double)outputFrequency
                    + outputPlaybackLatencySeconds;
            }
        }
    }

    private void DispatchWordStartEvents()
    {
        List<string> words = null;
        double now = MonotonicSeconds();
        lock (playbackLock)
        {
            while (readyWordStarts.Count > 0
                && readyWordStarts.Peek().playbackTime <= now)
            {
                words ??= new List<string>();
                words.Add(readyWordStarts.Dequeue().word);
            }
        }

        if (words == null)
        {
            return;
        }
        foreach (string word in words)
        {
            WordStarted?.Invoke(word);
        }
    }

    private void DiscardWordStartsBeforePlaybackCursor()
    {
        while (pendingWordStarts.Count > 0
            && pendingWordStarts.Peek().samplePosition < outputSamplesConsumed)
        {
            pendingWordStarts.Dequeue();
        }
    }

    private void OnDestroy()
    {
        OVRManager.HMDMounted -= OnHeadsetMounted;
        OVRManager.HMDUnmounted -= OnHeadsetUnmounted;
        StopSession();
    }

    private bool EnqueuePacket(string json, double preparedTime)
    {
        bool startPump = false;
        lock (sendLock)
        {
            if (pendingSends.Count >= MaxPendingPackets)
            {
                HasError = true;
                sessionStarted = false;
                Debug.LogError("Relay send queue is full; stopping capture to preserve audio order.");
                return false;
            }

            pendingSends.Enqueue(new PendingPacket(json, preparedTime));
            lastPacketPreparedTime = preparedTime;
            if (!sendPumpRunning)
            {
                sendPumpRunning = true;
                startPump = true;
            }
        }

        if (startPump) _ = SendPendingPacketsAsync();
        return true;
    }

    private Task SendPendingPacketsAsync()
    {
        while (true)
        {
            PendingPacket packet;
            lock (sendLock)
            {
                if (pendingSends.Count == 0)
                {
                    sendPumpRunning = false;
                    return Task.CompletedTask;
                }

                packet = pendingSends.Dequeue();
            }

            if (socket == null || socket.State != WebSocketState.Open)
            {
                ResetSendState();
                HasError = true;
                sessionStarted = false;
                Debug.LogError("Relay is not connected; stopping capture.");
                return Task.CompletedTask;
            }

            try
            {
                // NativeWebSocket serializes concurrent sends internally. Do not await
                // here: waiting for transport completion can stall microphone capture.
                _ = ObserveSendCompletionAsync(socket.SendText(packet.Json), packet);
            }
            catch (Exception e)
            {
                HasError = true;
                sessionStarted = false;
                Debug.LogError("Relay audio send failed; stopping capture. " + e);
            }
        }
    }

    private async Task ObserveSendCompletionAsync(Task sendTask, PendingPacket packet)
    {
        try
        {
            await sendTask;
            lastSendCompletedTime = MonotonicSeconds();
            lastSendQueueDelayMilliseconds =
                (lastSendCompletedTime - packet.PreparedTime) * 1000.0;
        }
        catch (Exception e)
        {
            HasError = true;
            sessionStarted = false;
            Debug.LogError("Relay audio send failed; stopping capture. " + e);
        }
    }

    private void EmitDiagnosticsIfDue()
    {
        if (!diagnosticsEnabled) return;

        double now = MonotonicSeconds();
        if (now < nextDiagnosticsLogTime) return;
        nextDiagnosticsLogTime = now + Mathf.Max(0.25f, diagnosticsLogIntervalSeconds);

        int pendingInputSamples = inputPending.Count;
        int pendingPackets;
        lock (sendLock) pendingPackets = pendingSends.Count;

        int pendingOutputSamples;
        bool playbackStarted;
        lock (playbackLock)
        {
            pendingOutputSamples = playback.Count;
            playbackStarted = playbackStartedPending;
            playbackStartedPending = false;
        }

        if (playbackStarted)
            Debug.LogFormat("[GPT-Live diagnostics] Playback began at {0:0.0} ms.", lastPlaybackStartedTime * 1000.0);

        Debug.LogFormat(
            "[GPT-Live diagnostics] Input prepared {0:0.0} ms ago; last send completed {1:0.0} ms ago " +
            "(queue delay {2:0.0} ms); incoming audio {3:0.0} ms ago ({4} samples); " +
            "input pending {5} samples, send queue {6} packets, output pending {7} samples.",
            AgeMilliseconds(now, lastPacketPreparedTime),
            AgeMilliseconds(now, lastSendCompletedTime),
            lastSendQueueDelayMilliseconds,
            AgeMilliseconds(now, lastIncomingAudioTime),
            lastIncomingAudioSamples,
            pendingInputSamples,
            pendingPackets,
            pendingOutputSamples);
    }

    private static double AgeMilliseconds(double now, double timestamp)
    {
        return timestamp > 0 ? (now - timestamp) * 1000.0 : -1.0;
    }

    private static double MonotonicSeconds()
    {
        return (double)MonotonicClock.ElapsedTicks / Stopwatch.Frequency;
    }

    private sealed class PendingPacket
    {
        public readonly string Json;
        public readonly double PreparedTime;

        public PendingPacket(string json, double preparedTime)
        {
            Json = json;
            PreparedTime = preparedTime;
        }
    }

    [Serializable] private class LiveEvent
    {
        public string type = "";
        public string delta = "";
        public string word = "";
    }

    private readonly struct PendingWordStart
    {
        public readonly long samplePosition;
        public readonly string word;

        public PendingWordStart(long samplePosition, string word)
        {
            this.samplePosition = samplePosition;
            this.word = word;
        }
    }

    private readonly struct ScheduledWordStart
    {
        public readonly string word;
        public readonly double playbackTime;

        public ScheduledWordStart(string word, double playbackTime)
        {
            this.word = word;
            this.playbackTime = playbackTime;
        }
    }

}
