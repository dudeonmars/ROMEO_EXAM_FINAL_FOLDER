using UnityEngine;

public sealed class ApartmentEvaluationSettings : MonoBehaviour
{
    private static readonly string[] StateIntroductionMarker =
    {
        "the", "orb", "has", "four", "visual", "states"
    };
    private static readonly string[] StateIntroductionEndMarker =
    {
        "status", "cues", "only"
    };

    public enum Scenario
    {
        ScenarioA,
        ScenarioB
    }

    public enum Condition
    {
        VoiceOnly,
        Embodied
    }

    [Header("Evaluation selection")]
    public Scenario scenario = Scenario.ScenarioA;
    public Condition condition = Condition.VoiceOnly;

    [Header("Existing scene objects")]
    public QuestLiveVoice voice;
    public Transform orbRoot;

    private NanadeTestStuff.NanadeOrbController orbController;
    private bool showingStateIntroduction;
    private int stateIntroductionMarkerProgress;
    private int stateIntroductionEndMarkerProgress;

    private void Awake()
    {
        if (voice == null)
        {
            voice = GetComponent<QuestLiveVoice>();
        }

        if (voice == null)
        {
            Debug.LogError("[Apartment evaluation] QuestLiveVoice is required to start the evaluation.");
            enabled = false;
            return;
        }

        if (orbRoot == null)
        {
            Debug.LogError("[Apartment evaluation] Assign the existing orb root to the evaluation settings.");
            enabled = false;
            return;
        }

        ApplyCondition();
        ConfigureScenarioRelayUrl();
        ConfigureStateIntroduction();
    }

    private void ConfigureStateIntroduction()
    {
        if (condition != Condition.Embodied)
        {
            return;
        }

        orbController = orbRoot.GetComponentInChildren<NanadeTestStuff.NanadeOrbController>(true);
        if (orbController == null)
        {
            Debug.LogError("[Apartment evaluation] Embodied condition requires a NanadeOrbController.");
            enabled = false;
            return;
        }

        voice.WordStarted += HandleAssistantWordStarted;
    }

    private void HandleAssistantWordStarted(string word)
    {
        string normalizedWord = word.Trim().Trim(',', '.', ':', ';', '!', '?').ToLowerInvariant();
        if (!showingStateIntroduction)
        {
            if (MatchesMarker(
                normalizedWord,
                StateIntroductionMarker,
                ref stateIntroductionMarkerProgress))
            {
                showingStateIntroduction = true;
                stateIntroductionEndMarkerProgress = 0;
            }

            return;
        }

        switch (normalizedWord)
        {
            case "idle":
                orbController.SetVisualStateOverride(NanadeTestStuff.NanadeOrbState.Idle);
                break;
            case "listening":
                orbController.SetVisualStateOverride(NanadeTestStuff.NanadeOrbState.Listening);
                break;
            case "thinking":
                orbController.SetVisualStateOverride(NanadeTestStuff.NanadeOrbState.Thinking);
                break;
            case "speaking":
                orbController.SetVisualStateOverride(NanadeTestStuff.NanadeOrbState.Speaking);
                break;
        }

        if (MatchesMarker(
            normalizedWord,
            StateIntroductionEndMarker,
            ref stateIntroductionEndMarkerProgress))
        {
            showingStateIntroduction = false;
            stateIntroductionMarkerProgress = 0;
            orbController.ClearVisualStateOverride();
        }
    }

    private static bool MatchesMarker(string word, string[] marker, ref int matchedWords)
    {
        matchedWords = word == marker[matchedWords]
            ? matchedWords + 1
            : word == marker[0] ? 1 : 0;
        if (matchedWords < marker.Length)
        {
            return false;
        }

        matchedWords = 0;
        return true;
    }

    private void OnDestroy()
    {
        if (voice != null)
        {
            voice.WordStarted -= HandleAssistantWordStarted;
        }

        if (orbController != null)
        {
            orbController.ClearVisualStateOverride();
        }
    }

    private void ApplyCondition()
    {
        if (condition == Condition.Embodied)
        {
            return;
        }

        foreach (Behaviour orbBehaviour in orbRoot.GetComponentsInChildren<Behaviour>(true))
        {
            if (orbBehaviour is NanadeTestStuff.NanadeOrbController
                || orbBehaviour is NanadeTestStuff.NanadeOrbCore
                || orbBehaviour is NanadeTestStuff.NanadeOrbEar
                || orbBehaviour is NanadeTestStuff.NanadeOrbRing)
            {
                orbBehaviour.enabled = false;
            }
        }

        HideOrbRenderers();
    }

    private void HideOrbRenderers()
    {
        foreach (Renderer orbRenderer in orbRoot.GetComponentsInChildren<Renderer>(true))
        {
            if (orbRenderer.enabled)
            {
                orbRenderer.enabled = false;
            }
        }
    }

    private void ConfigureScenarioRelayUrl()
    {
        string scenarioId = scenario == Scenario.ScenarioA ? "a" : "b";
        string conditionId = condition == Condition.Embodied ? "embodied" : "voice-only";
        voice.relayUrl = AddEvaluationRoute(voice.relayUrl, scenarioId, conditionId);
        voice.editorRelayUrl = AddEvaluationRoute(voice.editorRelayUrl, scenarioId, conditionId);
    }

    private static string AddEvaluationRoute(string baseUrl, string scenarioId, string conditionId)
    {
        int queryIndex = baseUrl.IndexOf('?');
        string address = queryIndex >= 0 ? baseUrl.Substring(0, queryIndex) : baseUrl;
        return address.TrimEnd('/') + "/apartment-selection?scenario=" + scenarioId
            + "&condition=" + conditionId;
    }
}
